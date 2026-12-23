#include "ObstacleMap.h"
#include <fstream>
#include <iterator>
#include <cstdio>

////////////////////////////////////////////////////////////////////////
// ObstacleMap
////////////////////////////////////////////////////////////////////////
namespace
{
	uint32_t RdU32(const std::vector<uint8_t>& b, size_t o) { return b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | ((uint32_t)b[o + 3] << 24); }
	uint16_t RdU16(const std::vector<uint8_t>& b, size_t o) { return (uint16_t)(b[o] | (b[o + 1] << 8)); }

	// 셀 값: EMPTY 0, LOW 1, WALL 2, DEST 3 + level*16 (level 1~10)
	uint8_t Classify(uint8_t r, uint8_t g, uint8_t b)
	{
		if (r >= 150 && g <= 100 && b <= 100)
		{
			int level = 1 + (r - 150) * 9 / 105;
			return (uint8_t)(ObstacleMap::DEST + level * 16);
		}
		if (b >= 150 && r <= 100 && g <= 100) return ObstacleMap::CELL_FLAG;
		if (g >= 150 && r <= 100 && b <= 100) return ObstacleMap::CELL_SPAWN;
		// v0.20 지형 (game-spec 21장): 판정만 기존 종류로. 클라 임포터는 같은 색으로 지형 메시를 따로 만든다
		switch (ObstacleMap::TerrainOf(r, g, b))
		{
		case ObstacleMap::TERRAIN_HILL: return ObstacleMap::WALL;     // 언덕 = 벽 (이동·총알·시야 차단)
		case ObstacleMap::TERRAIN_RIVER: return ObstacleMap::LOW;     // 강 = 낮은 엄폐물 (이동만 차단)
		case ObstacleMap::TERRAIN_BRIDGE: return ObstacleMap::EMPTY;  // 다리 = 빈 칸
		default: break;
		}
		int lum = (299 * r + 587 * g + 114 * b) / 1000;
		if (lum < 64) return ObstacleMap::WALL;
		if (lum < 224) return ObstacleMap::LOW;
		return ObstacleMap::EMPTY;
	}
}

bool ObstacleMap::LoadBmp(const char* path, std::string& err)
{
	std::ifstream f(path, std::ios::binary);
	if (!f) { err = "file not found"; return false; }
	std::vector<uint8_t> b((std::istreambuf_iterator<char>(f)), std::istreambuf_iterator<char>());
	if (b.size() < 54 || b[0] != 'B' || b[1] != 'M') { err = "not a BMP file"; return false; }

	uint32_t offBits = RdU32(b, 10);
	uint32_t hdrSize = RdU32(b, 14);
	int32_t width = (int32_t)RdU32(b, 18);
	int32_t height = (int32_t)RdU32(b, 22);
	uint16_t bpp = RdU16(b, 28);
	uint32_t compression = RdU32(b, 30);
	uint32_t clrUsed = hdrSize >= 40 ? RdU32(b, 46) : 0;

	bool topDown = height < 0;
	if (topDown) height = -height;
	if (width <= 0 || height <= 0) { err = "invalid size"; return false; }
	if (!(compression == 0 || (compression == 3 && (bpp == 32 || bpp == 16))))
	{
		err = "compressed BMP not supported (save as 24-bit / 16-color / monochrome bitmap)";
		return false;
	}
	if (bpp != 1 && bpp != 4 && bpp != 8 && bpp != 24 && bpp != 32) { err = "unsupported bit depth " + std::to_string(bpp); return false; }

	// 팔레트
	std::vector<uint8_t> palType;
	if (bpp <= 8)
	{
		uint32_t n = clrUsed ? clrUsed : (1u << bpp);
		size_t po = 14 + hdrSize;
		if (po + n * 4 > b.size()) { err = "palette truncated"; return false; }
		for (uint32_t i = 0; i < n; i++)
			palType.push_back(Classify(b[po + i * 4 + 2], b[po + i * 4 + 1], b[po + i * 4 + 0]));
	}

	size_t stride = (((size_t)width * bpp + 31) / 32) * 4;
	if (offBits + stride * height > b.size()) { err = "pixel data truncated"; return false; }

	const int W = MapConst::WorldCellsX, H = MapConst::WorldCellsY;
	m_cells.assign((size_t)W * H, EMPTY);
	m_wall = m_low = m_dest = 0;
	int useW = width < W ? width : W;
	int useH = height < H ? height : H;
	for (int row = 0; row < height; row++)
	{
		// row: 저장 순서. 이미지 위에서부터의 행 번호 → 월드 z = height-1-rowFromTop
		int rowFromTop = topDown ? row : (height - 1 - row);
		int z = height - 1 - rowFromTop;
		if (z >= useH) continue;
		const uint8_t* p = &b[offBits + stride * row];
		for (int x = 0; x < useW; x++)
		{
			uint8_t t;
			switch (bpp)
			{
			case 1: { int idx = (p[x >> 3] >> (7 - (x & 7))) & 1; t = idx < (int)palType.size() ? palType[idx] : (uint8_t)EMPTY; break; }
			case 4: { int idx = (x & 1) ? (p[x >> 1] & 0x0F) : (p[x >> 1] >> 4); t = idx < (int)palType.size() ? palType[idx] : (uint8_t)EMPTY; break; }
			case 8: { int idx = p[x]; t = idx < (int)palType.size() ? palType[idx] : (uint8_t)EMPTY; break; }
			case 24: t = Classify(p[x * 3 + 2], p[x * 3 + 1], p[x * 3]); break;
			default: t = Classify(p[x * 4 + 2], p[x * 4 + 1], p[x * 4]); break;
			}
			m_cells[(size_t)z * W + x] = t;
			if (t == WALL) m_wall++;
			else if (t == LOW) m_low++;
			else if ((t & 3) == DEST) m_dest++;
		}
	}
	m_imgW = width;
	m_imgH = height;
	m_loaded = true;
	ComputeHash();
	BuildCovers();
	if ((int)m_covers.size() > MAX_COVERS) { err = "too many destructible covers"; m_loaded = false; return false; }
	return true;
}

// 파괴 가능 엄폐물 묶음 만들기: 같은 셀 값으로 상하좌우 이어진 칸 = 1개. z→x 순서로 처음 만나는 묶음부터 id 0,1,2...
void ObstacleMap::BuildCovers()
{
	const int W = MapConst::WorldCellsX, H = MapConst::WorldCellsY;
	m_coverOf.assign((size_t)W * H, 0);
	m_covers.clear();
	m_coverCells.clear();
	std::vector<uint32_t> stack;
	for (int z = 0; z < H; z++)
		for (int x = 0; x < W; x++)
		{
			size_t i = (size_t)z * W + x;
			uint8_t v = m_cells[i];
			if ((v & 3) != DEST || m_coverOf[i] != 0) continue;
			if ((int)m_covers.size() >= MAX_COVERS) { m_covers.push_back(Cover{}); return; }
			Cover c{};
			c.id = (uint16_t)m_covers.size();
			c.maxHp = (uint8_t)((v >> 4) * 10);
			c.x0 = c.x1 = x; c.z0 = c.z1 = z;
			c.cellStart = (uint32_t)m_coverCells.size();
			uint16_t mark = (uint16_t)(c.id + 1);
			m_coverOf[i] = mark;
			stack.clear();
			stack.push_back((uint32_t)i);
			while (!stack.empty())
			{
				uint32_t cur = stack.back(); stack.pop_back();
				m_coverCells.push_back(cur);
				int cx = (int)(cur % W), cz = (int)(cur / W);
				if (cx < c.x0) c.x0 = cx; if (cx > c.x1) c.x1 = cx;
				if (cz < c.z0) c.z0 = cz; if (cz > c.z1) c.z1 = cz;
				const int nx[4] = { cx + 1, cx - 1, cx, cx }, nz[4] = { cz, cz, cz + 1, cz - 1 };
				for (int k = 0; k < 4; k++)
				{
					if (nx[k] < 0 || nz[k] < 0 || nx[k] >= W || nz[k] >= H) continue;
					size_t j = (size_t)nz[k] * W + nx[k];
					if (m_cells[j] != v || m_coverOf[j] != 0) continue;
					m_coverOf[j] = mark;
					stack.push_back((uint32_t)j);
				}
			}
			c.cellCount = (uint32_t)m_coverCells.size() - c.cellStart;
			c.cx = (c.x0 + c.x1 + 1) * 0.5f;
			c.cz = (c.z0 + c.z1 + 1) * 0.5f;
			c.sx = MapConst::ToSectorX(c.cx);
			c.sy = MapConst::ToSectorZ(c.cz);
			m_covers.push_back(c);
		}
}

float ObstacleMap::DistanceToCover(int coverId, float x, float z) const
{
	if (coverId < 0 || coverId >= (int)m_covers.size()) return 1e30f;
	const Cover& c = m_covers[coverId];
	const int W = MapConst::WorldCellsX;
	float best = 1e30f;
	for (uint32_t k = 0; k < c.cellCount; k++)
	{
		uint32_t cell = m_coverCells[c.cellStart + k];
		float x0 = (float)(cell % W), z0 = (float)(cell / W);
		float nx = x < x0 ? x0 : (x > x0 + 1 ? x0 + 1 : x);
		float nz = z < z0 ? z0 : (z > z0 + 1 ? z0 + 1 : z);
		float d = sqrtf((x - nx) * (x - nx) + (z - nz) * (z - nz));
		if (d < best) best = d;
	}
	return best;
}

void ObstacleMap::ComputeHash()
{
	// FNV-1a 32bit, 셀 타입 바이트를 z=0..749, x=0..1049 순서로. 클라 ObstacleMapImporter와 동일해야 한다.
	uint32_t h = 2166136261u;
	for (size_t i = 0; i < m_cells.size(); i++)
	{
		h ^= m_cells[i];
		h *= 16777619u;
	}
	m_hash = h;
}

bool ObstacleMap::CircleBlocked(float x, float z, float r, const uint8_t* destroyed) const
{
	if (!m_loaded) return false;
	int x0 = (int)floorf(x - r), x1 = (int)floorf(x + r);
	int z0 = (int)floorf(z - r), z1 = (int)floorf(z + r);
	for (int cz = z0; cz <= z1; cz++)
		for (int cx = x0; cx <= x1; cx++)
		{
			if (!BlocksMove(cx, cz, destroyed)) continue;
			float nx = x < cx ? (float)cx : (x > cx + 1 ? (float)cx + 1 : x);
			float nz = z < cz ? (float)cz : (z > cz + 1 ? (float)cz + 1 : z);
			float dx = x - nx, dz = z - nz;
			if (dx * dx + dz * dz < r * r) return true;
		}
	return false;
}

bool ObstacleMap::SegmentBlocked(float ax, float az, float bx, float bz, bool bullets, const uint8_t* destroyed, int ignoreCover) const
{
	if (!m_loaded) return false;
	int cx = (int)floorf(ax), cz = (int)floorf(az);
	int ex = (int)floorf(bx), ez = (int)floorf(bz);
	float dx = bx - ax, dz = bz - az;
	int stepX = dx > 0 ? 1 : (dx < 0 ? -1 : 0);
	int stepZ = dz > 0 ? 1 : (dz < 0 ? -1 : 0);
	const float INF = 1e30f;
	float tDeltaX = stepX ? fabsf(1.0f / dx) : INF;
	float tDeltaZ = stepZ ? fabsf(1.0f / dz) : INF;
	float tMaxX = stepX > 0 ? (cx + 1 - ax) / dx : (stepX < 0 ? (ax - cx) / -dx : INF);
	float tMaxZ = stepZ > 0 ? (cz + 1 - az) / dz : (stepZ < 0 ? (az - cz) / -dz : INF);

	for (int guard = 0; guard < 20000; guard++)
	{
		bool blocked;
		if (!bullets) blocked = BlocksMove(cx, cz, destroyed);
		else
		{
			uint8_t t = At(cx, cz);
			if (t == WALL) blocked = true;
			else if (t == DEST)
			{
				int id = CoverAt(cx, cz);
				blocked = id != ignoreCover && !(destroyed && id >= 0 && destroyed[id]);
			}
			else blocked = false;
		}
		if (blocked) return true;
		if (cx == ex && cz == ez) return false;
		if (tMaxX < tMaxZ) { if (tMaxX > 1.0f) return false; cx += stepX; tMaxX += tDeltaX; }
		else { if (tMaxZ > 1.0f) return false; cz += stepZ; tMaxZ += tDeltaZ; }
	}
	return true;
}

////////////////////////////////////////////////////////////////////////
// 높이 필드 (game-spec 24장)
////////////////////////////////////////////////////////////////////////
bool ObstacleMap::LoadFloor(const char* path, std::string& err)
{
	m_floorLoaded = false;
	m_floor.clear();
	m_floorCells = 0;
	m_floorHash = 0;
	std::ifstream f(path, std::ios::binary);
	if (!f) { err = "file not found"; return false; }
	std::vector<uint8_t> b((std::istreambuf_iterator<char>(f)), std::istreambuf_iterator<char>());
	const size_t n = (size_t)MapConst::WorldCellsX * MapConst::WorldCellsY;
	if (b.size() != n) { err = "size mismatch (expected " + std::to_string(MapConst::WorldCellsX) + "x" + std::to_string(MapConst::WorldCellsY) + " bytes)"; return false; }
	int bad = 0;
	uint32_t h = 2166136261u;
	for (size_t i = 0; i < n; i++)
	{
		// 올라설 수 있는 칸은 LOW만. 맵과 어긋난 값(벽·빈 칸 위의 높이)은 버린다
		if (b[i] && (!m_loaded || (m_cells[i] & 3) != LOW)) { b[i] = 0; bad++; }
		if (b[i] > 12) b[i] = 12;   // 최대 1.2m
		if (b[i]) m_floorCells++;
		h ^= b[i];
		h *= 16777619u;
	}
	m_floor.swap(b);
	m_floorHash = h;
	m_floorLoaded = true;
	if (bad) err = "ignored " + std::to_string(bad) + " cells that are not low cover";
	return true;
}

bool ObstacleMap::CanEnter(int x, int z, float y, const uint8_t* destroyed, const HeightParams& hp, float tol) const
{
	uint8_t t = At(x, z);
	if (t == EMPTY) return true;
	if (t == WALL) return false;
	if (t == DEST)
	{
		int id = CoverAt(x, z);
		return destroyed && id >= 0 && destroyed[id];
	}
	float f = FloorAt(x, z);       // LOW
	if (f <= 0) return false;      // 물·올라설 수 없는 낮은 엄폐물
	return f <= y + hp.stepHeight + tol;
}

bool ObstacleMap::CircleBlockedAt(float x, float z, float r, float y, const uint8_t* destroyed, const HeightParams& hp, float tol) const
{
	if (!m_loaded) return false;
	int x0 = (int)floorf(x - r), x1 = (int)floorf(x + r);
	int z0 = (int)floorf(z - r), z1 = (int)floorf(z + r);
	for (int cz = z0; cz <= z1; cz++)
		for (int cx = x0; cx <= x1; cx++)
		{
			if (CanEnter(cx, cz, y, destroyed, hp, tol)) continue;
			float nx = x < cx ? (float)cx : (x > cx + 1 ? (float)cx + 1 : x);
			float nz = z < cz ? (float)cz : (z > cz + 1 ? (float)cz + 1 : z);
			float dx = x - nx, dz = z - nz;
			if (dx * dx + dz * dz < r * r) return true;
		}
	return false;
}

float ObstacleMap::FootFloor(float x, float z, float r) const
{
	if (!m_floorLoaded) return 0;
	float best = 0;
	int x0 = (int)floorf(x - r), x1 = (int)floorf(x + r);
	int z0 = (int)floorf(z - r), z1 = (int)floorf(z + r);
	for (int cz = z0; cz <= z1; cz++)
		for (int cx = x0; cx <= x1; cx++)
		{
			float f = FloorAt(cx, cz);
			if (f <= best) continue;
			float nx = x < cx ? (float)cx : (x > cx + 1 ? (float)cx + 1 : x);
			float nz = z < cz ? (float)cz : (z > cz + 1 ? (float)cz + 1 : z);
			float dx = x - nx, dz = z - nz;
			if (dx * dx + dz * dz < r * r) best = f;
		}
	return best;
}

bool ObstacleMap::StepMove(VState& s, float ax, float az, float bx, float bz, float dt, float r,
                           const uint8_t* destroyed, const HeightParams& hp, float tol, float* outX, float* outZ) const
{
	float dx = bx - ax, dz = bz - az;
	float len = sqrtf(dx * dx + dz * dz);
	if (dt < 0) dt = 0;
	int n = (int)ceilf(len / 0.25f);
	int nt = (int)ceilf(dt / 0.05f);
	if (nt > n) n = nt;
	if (n < 1) n = 1;
	if (n > 4000) n = 4000;
	const float sdt = dt / (float)n;
	float px = ax, pz = az;
	bool ok = true;
	for (int i = 1; i <= n; i++)
	{
		float t = (float)i / (float)n;
		float nx = ax + dx * t, nz = az + dz * t;
		if (s.air) { s.y += s.vy * sdt - 0.5f * hp.gravity * sdt * sdt; s.vy -= hp.gravity * sdt; }   // 정확한 포물선 (조각 크기와 무관)
		if (!CanEnter((int)floorf(nx), (int)floorf(nz), s.y, destroyed, hp, tol)) { ok = false; break; }
		float f = FootFloor(nx, nz, r);
		if (f > s.y + hp.stepHeight + tol) { ok = false; break; }   // 원이 발보다 높은 칸에 걸침
		px = nx; pz = nz;
		if (s.y < f)
		{
			s.y = f;                                    // 착지 또는 계단 오르기
			if (s.vy <= 0) { s.vy = 0; s.air = false; }
		}
		else if (!s.air && s.y > f + 0.01f) { s.air = true; s.vy = 0; }   // 발밑이 꺼짐 → 떨어지기 시작
	}
	if (ok && CircleBlockedAt(px, pz, r, s.y, destroyed, hp, tol)) ok = false;
	if (outX) *outX = px;
	if (outZ) *outZ = pz;
	return ok;
}

void ObstacleMap::LobLanding(float ax, float az, float ay, float bx, float bz, float& lx, float& lz, float& hitY, bool& hitWall) const
{
	hitY = 0; hitWall = false;
	float dx = bx - ax, dz = bz - az;
	float len = sqrtf(dx * dx + dz * dz);
	int n = (int)ceilf(len / 0.25f);
	if (n > 4000) n = 4000;
	lx = ax; lz = az;
	if (n <= 0) return;
	// 2026-12-11: 포물선 높이로 벽을 넘거나 벽에 맞는다
	float y0 = ay + LobStartHeight;
	float y1 = FloorAt((int)floorf(bx), (int)floorf(bz)) + LobEndHeight;
	float arc = len * 0.35f;
	if (arc < 2.0f) arc = 2.0f;
	for (int i = 1; i <= n; i++)
	{
		float t = (float)i / (float)n;
		float px = ax + dx * t, pz = az + dz * t;
		if (At((int)floorf(px), (int)floorf(pz)) == WALL)
		{
			float y = y0 + (y1 - y0) * t + 4.0f * arc * t * (1.0f - t);
			if (y < LobWallHeight) { hitWall = true; hitY = y; return; }      // 벽에 맞음 → 마지막 빈 지점(벽면 바로 앞), 맞은 높이 y
			continue;                            // 벽 위로 넘어감
		}
		lx = px; lz = pz;
	}
}

float ObstacleMap::BulletDistance(float ax, float az, float dx, float dz, float maxDist, const uint8_t* destroyed) const
{
	if (!m_loaded) return maxDist;
	for (float d = 0.1f; d < maxDist; d += 0.1f)
	{
		int cx = (int)floorf(ax + dx * d), cz = (int)floorf(az + dz * d);
		uint8_t t = At(cx, cz);
		if (t == WALL) return d;
		if (t == DEST)
		{
			int id = CoverAt(cx, cz);
			if (!(destroyed && id >= 0 && destroyed[id])) return d;
		}
	}
	return maxDist;
}

float ObstacleMap::BulletGroundStop(float ax, float az, float y0, float slope, float dx, float dz, float maxDist) const
{
	if (!m_loaded) return maxDist;
	for (float d = 0.1f; d < maxDist; d += 0.1f)
	{
		float y = y0 + slope * d;
		int cx = (int)floorf(ax + dx * d), cz = (int)floorf(az + dz * d);
		float top = At(cx, cz) == LOW ? FloorAt(cx, cz) : 0.0f;
		if (y < top) return d;
	}
	return maxDist;
}

bool ObstacleMap::FindFree(float& x, float& z, float r, float maxDist) const
{
	if (!CircleBlocked(x, z, r)) return true;
	for (float d = 1.0f; d <= maxDist; d += 1.0f)
	{
		int n = (int)(d * 6.2832f / 1.0f) + 8;
		for (int i = 0; i < n; i++)
		{
			float a = 6.2832f * i / n;
			float tx = x + cosf(a) * d, tz = z + sinf(a) * d;
			if (tx < MapConst::MinPos || tz < MapConst::MinPos || tx > MapConst::MaxPosX || tz > MapConst::MaxPosZ) continue;
			if (!CircleBlocked(tx, tz, r)) { x = tx; z = tz; return true; }
		}
	}
	return false;
}

// 같은 셀 값으로 상하좌우 이어진 칸 묶음 = 지점 1개, 위치 = 칸 중심 평균. z→x 순서로 처음 만나는 묶음부터
void ObstacleMap::CollectMarkers(uint8_t cellValue, std::vector<WarPoint>& out) const
{
	out.clear();
	if (!m_loaded) return;
	const int W = MapConst::WorldCellsX, H = MapConst::WorldCellsY;
	std::vector<uint8_t> seen((size_t)W * H, 0);
	std::vector<uint32_t> stack;
	for (int z = 0; z < H; z++)
		for (int x = 0; x < W; x++)
		{
			size_t i = (size_t)z * W + x;
			if (m_cells[i] != cellValue || seen[i]) continue;
			double sx = 0, sz = 0;
			int n = 0;
			seen[i] = 1;
			stack.clear();
			stack.push_back((uint32_t)i);
			while (!stack.empty())
			{
				uint32_t cur = stack.back(); stack.pop_back();
				int cx = (int)(cur % W), cz = (int)(cur / W);
				sx += cx + 0.5; sz += cz + 0.5; n++;
				const int nx[4] = { cx + 1, cx - 1, cx, cx }, nz[4] = { cz, cz, cz + 1, cz - 1 };
				for (int k = 0; k < 4; k++)
				{
					if (nx[k] < 0 || nz[k] < 0 || nx[k] >= W || nz[k] >= H) continue;
					size_t j = (size_t)nz[k] * W + nx[k];
					if (m_cells[j] != cellValue || seen[j]) continue;
					seen[j] = 1;
					stack.push_back((uint32_t)j);
				}
			}
			WarPoint p{};
			p.x = (float)(sx / n);
			p.z = (float)(sz / n);
			p.region = (uint8_t)MapConst::RegionOfPos(p.x, p.z);
			p.generated = false;
			out.push_back(p);
		}
}

void ObstacleMap::FinalizeWarPoints(std::vector<std::string>& warnings)
{
	char buf[160];
	std::vector<WarPoint> raw;

	// 깃발 (v11, game-spec 22.2): 본진을 뺀 거점마다 1개, 위치 = 거점(점령 탑) 중심.
	//  BMP에 깃발 마커가 있으면 그 거점(가장 가까운 거점)의 위치를 덮어쓴다 (거점마다 첫 번째만)
	CollectMarkers(CELL_FLAG, raw);
	m_flags.clear();
	for (int r = 0; r < MapConst::Regions; r++) m_flagOf[r] = -1;
	int ignoredBase = 0, duplicates = 0, fromBmp = 0;
	std::vector<int> bmpFlag(MapConst::Regions, -1);
	for (int i = 0; i < (int)raw.size(); i++)
	{
		int r = raw[i].region;
		if (WarMapData::Points[r].isBase) { ignoredBase++; continue; }
		if (bmpFlag[r] >= 0) { duplicates++; continue; }
		bmpFlag[r] = i;
	}
	for (int r = 0; r < MapConst::Regions; r++)
	{
		if (WarMapData::Points[r].isBase) continue;
		WarPoint p{};
		if (bmpFlag[r] >= 0) { p = raw[bmpFlag[r]]; fromBmp++; }
		else
		{
			p.x = WarMapData::Points[r].x;      // 탑이 서 있어도 그대로 (점령은 거리로만 판정)
			p.z = WarMapData::Points[r].z;
			p.generated = true;
		}
		p.region = (uint8_t)r;
		m_flagOf[r] = (int)m_flags.size();
		m_flags.push_back(p);
	}
	if (fromBmp && m_loaded) { snprintf(buf, sizeof(buf), "[map] %d flags from BMP markers override point positions", fromBmp); warnings.push_back(buf); }
	if (duplicates) { snprintf(buf, sizeof(buf), "[map] %d extra flags ignored (one flag per point)", duplicates); warnings.push_back(buf); }
	if (ignoredBase) { snprintf(buf, sizeof(buf), "[map] %d flags in bases ignored", ignoredBase); warnings.push_back(buf); }

	// 부활 거점 (v11): WarMapData::Spawns 순서 그대로 (id = 순서). 칸이 막혀 있으면 가장 가까운 빈 자리로
	CollectMarkers(CELL_SPAWN, raw);
	if (!raw.empty() && m_loaded) { snprintf(buf, sizeof(buf), "[map] %d BMP spawn markers ignored (v11: WarMapData)", (int)raw.size()); warnings.push_back(buf); }
	m_spawns.clear();
	int moved = 0;
	for (int i = 0; i < WarMapData::SpawnCount; i++)
	{
		const WarMapData::Spawn& s = WarMapData::Spawns[i];
		WarPoint p{};
		p.x = s.x; p.z = s.z;
		p.region = s.point;
		p.generated = false;
		if (m_loaded && CircleBlocked(p.x, p.z, 1.5f))
		{
			FindFree(p.x, p.z, 1.5f, 40.0f);
			moved++;
		}
		m_spawns.push_back(p);
	}
	if (moved && m_loaded) { snprintf(buf, sizeof(buf), "[map] %d spawn points moved to free cells", moved); warnings.push_back(buf); }
}
