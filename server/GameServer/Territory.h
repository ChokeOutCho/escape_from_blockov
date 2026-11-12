#pragma once
////////////////////////////////////////////////////////////////////////
// 진영전 영토 (game-spec 18.2, 18.5). NetLib 의존 없음 (DummyClient도 사용)
//  - 구역 7열 x 5행, 인덱스 r = cy*7 + cx. 진영 0 = 왼쪽(L), 1 = 오른쪽(R), 2 = 중립(N)
//  - 본진: L = cx 0, R = cx 6 (항상 그 진영 소유, 점령 불가, 깃발 없음)
//  - 시작: cx 0~2 = L, cx 3 = 중립, cx 4~6 = R
//  - 연결 영토: 본진에서 상하좌우로 자기 구역만 밟아 닿는 구역 (중립은 어느 쪽 영토도 아님)
//  - 점령 가능(진영 T): T 소유가 아님(상대 또는 중립) + 본진 아님 + T의 연결 영토와 상하좌우로 맞닿음
//  - 승리: L은 cx 5(R 본진 옆 열) 구역 하나, R은 cx 1 구역 하나라도 소유하면 즉시
////////////////////////////////////////////////////////////////////////
#include <cstdint>
#include <cstring>
#include "ObstacleMap.h"

namespace War
{
	const int RX = MapConst::RegionsX;          // 열 (7)
	const int RY = MapConst::RegionsY;          // 행 (5)
	const int REGIONS = MapConst::Regions;      // 35
	const uint8_t TEAM_L = 0, TEAM_R = 1;
	const uint8_t NEUTRAL = 2;                  // 소유자 없음 (영토 owner 값)
	const uint8_t NO_TEAM = 255;
	const int OWNER_BYTES = 13;                 // SC_TERRITORY Owner[13]
	const int NEUTRAL_BIT_BASE = 56;            // Owner 비트 56+r = 중립 (0~34 = R 소유)

	inline int RegionX(int r) { return r % RX; }
	inline int RegionY(int r) { return r / RX; }
	inline bool IsBase(int r) { int cx = RegionX(r); return cx == 0 || cx == RX - 1; }
	inline int BaseColumn(uint8_t team) { return team == TEAM_L ? 0 : RX - 1; }
	inline uint8_t Other(uint8_t team) { return team == TEAM_L ? TEAM_R : TEAM_L; }
	inline bool IsTeam(uint8_t owner) { return owner == TEAM_L || owner == TEAM_R; }

	struct TerritoryMap
	{
		uint8_t owner[REGIONS];

		void Reset()
		{
			for (int r = 0; r < REGIONS; r++)
			{
				int cx = RegionX(r);
				owner[r] = cx * 2 + 1 < RX ? TEAM_L : (cx * 2 + 1 > RX ? TEAM_R : NEUTRAL);
			}
		}

		// 진영 team의 연결 영토 (BFS)
		void Connected(uint8_t team, bool out[REGIONS]) const
		{
			for (int r = 0; r < REGIONS; r++) out[r] = false;
			int queue[REGIONS], head = 0, tail = 0;
			int bc = BaseColumn(team);
			for (int cy = 0; cy < RY; cy++)
			{
				int r = cy * RX + bc;
				if (owner[r] == team) { out[r] = true; queue[tail++] = r; }
			}
			while (head < tail)
			{
				int r = queue[head++];
				int cx = RegionX(r), cy = RegionY(r);
				const int nx[4] = { cx + 1, cx - 1, cx, cx }, ny[4] = { cy, cy, cy + 1, cy - 1 };
				for (int k = 0; k < 4; k++)
				{
					if (nx[k] < 0 || ny[k] < 0 || nx[k] >= RX || ny[k] >= RY) continue;
					int n = ny[k] * RX + nx[k];
					if (out[n] || owner[n] != team) continue;
					out[n] = true;
					queue[tail++] = n;
				}
			}
		}

		// 진영 team이 구역 r을 점령할 수 있는가 (conn = team의 연결 영토)
		bool CapturableBy(uint8_t team, int r, const bool conn[REGIONS]) const
		{
			if (r < 0 || r >= REGIONS || IsBase(r) || owner[r] == team) return false;
			int cx = RegionX(r), cy = RegionY(r);
			const int nx[4] = { cx + 1, cx - 1, cx, cx }, ny[4] = { cy, cy, cy + 1, cy - 1 };
			for (int k = 0; k < 4; k++)
			{
				if (nx[k] < 0 || ny[k] < 0 || nx[k] >= RX || ny[k] >= RY) continue;
				int n = ny[k] * RX + nx[k];
				if (owner[n] == team && conn[n]) return true;
			}
			return false;
		}

		// 승리 진영 (없으면 NO_TEAM): 상대 본진 옆 열의 구역을 하나라도 소유
		uint8_t Winner() const
		{
			for (int cy = 0; cy < RY; cy++)
			{
				if (owner[cy * RX + (RX - 2)] == TEAM_L) return TEAM_L;
				if (owner[cy * RX + 1] == TEAM_R) return TEAM_R;
			}
			return NO_TEAM;
		}

		int Count(uint8_t team) const
		{
			int n = 0;
			for (int r = 0; r < REGIONS; r++) if (owner[r] == team) n++;
			return n;
		}

		// SC_TERRITORY Owner[13]: bit r = 1이면 R 소유, bit 56+r = 1이면 중립 (둘 다 0이면 L)
		void Pack(uint8_t bits[OWNER_BYTES]) const
		{
			memset(bits, 0, OWNER_BYTES);
			for (int r = 0; r < REGIONS; r++)
			{
				int b = owner[r] == TEAM_R ? r : (owner[r] == NEUTRAL ? NEUTRAL_BIT_BASE + r : -1);
				if (b >= 0) bits[b >> 3] |= (uint8_t)(1 << (b & 7));
			}
		}
		void Unpack(const uint8_t bits[OWNER_BYTES])
		{
			for (int r = 0; r < REGIONS; r++)
			{
				int nb = NEUTRAL_BIT_BASE + r;
				if ((bits[nb >> 3] >> (nb & 7)) & 1) owner[r] = NEUTRAL;
				else owner[r] = (bits[r >> 3] >> (r & 7)) & 1 ? TEAM_R : TEAM_L;
			}
		}
	};
}
