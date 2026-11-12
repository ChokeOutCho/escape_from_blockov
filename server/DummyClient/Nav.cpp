#include "Nav.h"
#include <cmath>
#include <algorithm>

void NavField::Init(const ObstacleMap& map, float radius)
{
	m_w = MapConst::WorldCellsX;
	m_h = MapConst::WorldCellsY;
	m_walk.assign((size_t)m_w * m_h, 0);
	if (!map.Loaded()) { m_ready = false; return; }
	const float r = radius + 0.15f;
	const float lo = MapConst::MinPos + radius;
	for (int z = 0; z < m_h; z++)
		for (int x = 0; x < m_w; x++)
		{
			float cx = x + 0.5f, cz = z + 0.5f;
			if (cx < lo || cz < lo || cx > MapConst::MaxPosX - radius || cz > MapConst::MaxPosZ - radius) continue;
			if (!map.CircleBlocked(cx, cz, r)) m_walk[(size_t)z * m_w + x] = 1;
		}
	m_ready = true;
}

const std::vector<uint16_t>* NavField::Field(int region, float fx, float fz)
{
	if (!m_ready || region < 0 || region >= MapConst::Regions) return nullptr;
	std::lock_guard<std::mutex> g(m_lock);
	if (m_fields[region]) return m_fields[region].get();

	auto f = std::make_unique<std::vector<uint16_t>>((size_t)m_w * m_h, INF);
	std::vector<uint32_t> q;
	q.reserve((size_t)m_w * m_h / 4);
	// 출발: 깃발에서 2.5m 안의 걸을 수 있는 칸 (없으면 10·18·26·34m로 넓힘. 본진은 구역 가운데)
	int fcx = (int)floorf(fx), fcz = (int)floorf(fz);
	for (int rad = 2; rad <= 34 && q.empty(); rad += 8)
		for (int z = fcz - rad; z <= fcz + rad; z++)
			for (int x = fcx - rad; x <= fcx + rad; x++)
			{
				if (!Walk(x, z)) continue;
				float dx = x + 0.5f - fx, dz = z + 0.5f - fz;
				if (dx * dx + dz * dz > (rad + 0.5f) * (rad + 0.5f)) continue;
				(*f)[(size_t)z * m_w + x] = 0;
				q.push_back((uint32_t)((size_t)z * m_w + x));
			}
	static const int DX[8] = { 1, -1, 0, 0, 1, 1, -1, -1 }, DZ[8] = { 0, 0, 1, -1, 1, -1, 1, -1 };
	for (size_t head = 0; head < q.size(); head++)
	{
		uint32_t c = q[head];
		int x = (int)(c % m_w), z = (int)(c / m_w);
		uint16_t d = (*f)[c];
		if (d >= INF - 1) continue;
		for (int k = 0; k < 8; k++)
		{
			int nx = x + DX[k], nz = z + DZ[k];
			if (!Walk(nx, nz)) continue;
			if (k >= 4 && (!Walk(x + DX[k], z) || !Walk(x, z + DZ[k]))) continue;     // 모서리를 깎지 않는다
			size_t n = (size_t)nz * m_w + nx;
			if ((*f)[n] != INF) continue;
			(*f)[n] = (uint16_t)(d + 1);
			q.push_back((uint32_t)n);
		}
	}
	m_fields[region] = std::move(f);
	return m_fields[region].get();
}

bool NavField::LineWalkable(float ax, float az, float bx, float bz) const
{
	if (!m_ready) return true;
	float dx = bx - ax, dz = bz - az;
	float len = sqrtf(dx * dx + dz * dz);
	int steps = std::max(1, (int)ceilf(len / 0.5f));
	for (int i = 0; i <= steps; i++)
	{
		float t = (float)i / (float)steps;
		if (!Walk((int)floorf(ax + dx * t), (int)floorf(az + dz * t))) return false;
	}
	return true;
}

bool NavField::Waypoint(int region, float fx, float fz, float x, float z, float& wx, float& wz)
{
	const std::vector<uint16_t>* fp = Field(region, fx, fz);
	if (!fp) return false;
	const std::vector<uint16_t>& f = *fp;
	static const int DX[8] = { 1, -1, 0, 0, 1, 1, -1, -1 }, DZ[8] = { 0, 0, 1, -1, 1, -1, 1, -1 };

	// 시작 칸: 지금 칸, 벽에 붙어 있으면 2칸 안에서 거리가 가장 작은 칸
	int cx = (int)floorf(x), cz = (int)floorf(z);
	int best = -1;
	uint16_t bestD = INF;
	for (int r = 0; r <= 2 && best < 0; r++)
		for (int zz = cz - r; zz <= cz + r; zz++)
			for (int xx = cx - r; xx <= cx + r; xx++)
			{
				if (!Walk(xx, zz)) continue;
				uint16_t d = f[(size_t)zz * m_w + xx];
				if (d < bestD) { bestD = d; best = zz * m_w + xx; }
			}
	if (best < 0 || bestD == INF) return false;

	// 거리가 줄어드는 방향으로 최대 16칸 따라간 뒤, 직선으로 걸어갈 수 있는 가장 먼 칸을 고른다
	int chain[17];
	int n = 0;
	chain[n++] = best;
	int cur = best;
	for (int step = 0; step < 16; step++)
	{
		int x0 = cur % m_w, z0 = cur / m_w;
		uint16_t d0 = f[cur];
		if (d0 == 0) break;
		int next = -1;
		uint16_t nd = d0;
		for (int k = 0; k < 8; k++)
		{
			int nx = x0 + DX[k], nz = z0 + DZ[k];
			if (!Walk(nx, nz)) continue;
			if (k >= 4 && (!Walk(x0 + DX[k], z0) || !Walk(x0, z0 + DZ[k]))) continue;
			uint16_t d = f[(size_t)nz * m_w + nx];
			if (d < nd) { nd = d; next = nz * m_w + nx; }
		}
		if (next < 0) break;
		chain[n++] = next;
		cur = next;
	}
	for (int i = n - 1; i >= 0; i--)
	{
		float px = chain[i] % m_w + 0.5f, pz = chain[i] / m_w + 0.5f;
		if (i == 0 || LineWalkable(x, z, px, pz)) { wx = px; wz = pz; return true; }
	}
	return false;
}

bool NavField::BuildLocal(float tx, float tz, Local& L) const
{
	L.ok = false;
	if (!m_ready) return false;
	const int W = LOCAL_R * 2 + 1;
	L.ox = (int)floorf(tx) - LOCAL_R;
	L.oz = (int)floorf(tz) - LOCAL_R;
	L.tx = tx; L.tz = tz;
	L.d.assign((size_t)W * W, INF);
	std::vector<uint16_t> q;
	q.reserve((size_t)W * W);
	int cx = (int)floorf(tx), cz = (int)floorf(tz);
	for (int rad = 1; rad <= 4 && q.empty(); rad++)
		for (int z = cz - rad; z <= cz + rad; z++)
			for (int x = cx - rad; x <= cx + rad; x++)
			{
				if (!Walk(x, z)) continue;
				int lx = x - L.ox, lz = z - L.oz;
				L.d[(size_t)lz * W + lx] = 0;
				q.push_back((uint16_t)(lz * W + lx));
			}
	if (q.empty()) return false;
	static const int DX[8] = { 1, -1, 0, 0, 1, 1, -1, -1 }, DZ[8] = { 0, 0, 1, -1, 1, -1, 1, -1 };
	for (size_t head = 0; head < q.size(); head++)
	{
		int c = q[head], lx = c % W, lz = c / W;
		int x = lx + L.ox, z = lz + L.oz;
		uint16_t dd = L.d[c];
		for (int k = 0; k < 8; k++)
		{
			int nlx = lx + DX[k], nlz = lz + DZ[k];
			if (nlx < 0 || nlz < 0 || nlx >= W || nlz >= W) continue;
			if (!Walk(x + DX[k], z + DZ[k])) continue;
			if (k >= 4 && (!Walk(x + DX[k], z) || !Walk(x, z + DZ[k]))) continue;
			size_t n = (size_t)nlz * W + nlx;
			if (L.d[n] != INF) continue;
			L.d[n] = (uint16_t)(dd + 1);
			q.push_back((uint16_t)n);
		}
	}
	L.ok = true;
	return true;
}

bool NavField::LocalWaypoint(const Local& L, float x, float z, float& wx, float& wz) const
{
	if (!L.ok) return false;
	const int W = LOCAL_R * 2 + 1;
	auto at = [&](int gx, int gz) -> uint16_t {
		int lx = gx - L.ox, lz = gz - L.oz;
		if (lx < 0 || lz < 0 || lx >= W || lz >= W) return INF;
		return L.d[(size_t)lz * W + lx];
	};
	static const int DX[8] = { 1, -1, 0, 0, 1, 1, -1, -1 }, DZ[8] = { 0, 0, 1, -1, 1, -1, 1, -1 };
	int cx = (int)floorf(x), cz = (int)floorf(z);
	int bx = 0, bz = 0;
	uint16_t bestD = INF;
	for (int r = 0; r <= 2 && bestD == INF; r++)
		for (int zz = cz - r; zz <= cz + r; zz++)
			for (int xx = cx - r; xx <= cx + r; xx++)
			{
				if (!Walk(xx, zz)) continue;
				uint16_t d = at(xx, zz);
				if (d < bestD) { bestD = d; bx = xx; bz = zz; }
			}
	if (bestD == INF) return false;
	int chainX[17], chainZ[17], n = 0;
	chainX[n] = bx; chainZ[n] = bz; n++;
	for (int step = 0; step < 16; step++)
	{
		uint16_t d0 = at(bx, bz);
		if (d0 == 0) break;
		int nx = -1, nz = -1;
		uint16_t nd = d0;
		for (int k = 0; k < 8; k++)
		{
			int xx = bx + DX[k], zz = bz + DZ[k];
			if (!Walk(xx, zz)) continue;
			if (k >= 4 && (!Walk(bx + DX[k], bz) || !Walk(bx, bz + DZ[k]))) continue;
			uint16_t d = at(xx, zz);
			if (d < nd) { nd = d; nx = xx; nz = zz; }
		}
		if (nx < 0) break;
		bx = nx; bz = nz;
		chainX[n] = bx; chainZ[n] = bz; n++;
	}
	for (int i = n - 1; i >= 0; i--)
	{
		float px = chainX[i] + 0.5f, pz = chainZ[i] + 0.5f;
		if (i == 0 || LineWalkable(x, z, px, pz)) { wx = px; wz = pz; return true; }
	}
	return false;
}
