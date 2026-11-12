#pragma once
////////////////////////////////////////////////////////////////////////
// 진영전 영토 (game-spec 18.2, 18.5). NetLib 의존 없음 (DummyClient도 사용)
//  - 구역 10x10, 인덱스 r = cy*10 + cx. 진영 0 = 왼쪽(L), 1 = 오른쪽(R)
//  - 본진: L = cx 0, R = cx 9 (항상 그 진영 소유, 점령 불가, 깃발 없음)
//  - 연결 영토: 본진에서 상하좌우로 자기 구역만 밟아 닿는 구역
//  - 점령 가능(진영 T): 상대 소유 + 본진 아님 + T의 연결 영토와 상하좌우로 맞닿음
//  - 승리: L은 cx 8 열 전부, R은 cx 1 열 전부를 소유
////////////////////////////////////////////////////////////////////////
#include <cstdint>
#include <cstring>
#include "ObstacleMap.h"

namespace War
{
	const int RC = MapConst::RegionCount;
	const int REGIONS = MapConst::Regions;
	const uint8_t TEAM_L = 0, TEAM_R = 1;
	const uint8_t NO_TEAM = 255;

	inline int RegionX(int r) { return r % RC; }
	inline int RegionY(int r) { return r / RC; }
	inline bool IsBase(int r) { int cx = RegionX(r); return cx == 0 || cx == RC - 1; }
	inline int BaseColumn(uint8_t team) { return team == TEAM_L ? 0 : RC - 1; }

	struct TerritoryMap
	{
		uint8_t owner[REGIONS];

		void Reset()
		{
			for (int r = 0; r < REGIONS; r++) owner[r] = RegionX(r) <= 4 ? TEAM_L : TEAM_R;
		}

		// 진영 team의 연결 영토 (BFS)
		void Connected(uint8_t team, bool out[REGIONS]) const
		{
			for (int r = 0; r < REGIONS; r++) out[r] = false;
			int queue[REGIONS], head = 0, tail = 0;
			int bc = BaseColumn(team);
			for (int cy = 0; cy < RC; cy++)
			{
				int r = cy * RC + bc;
				if (owner[r] == team) { out[r] = true; queue[tail++] = r; }
			}
			while (head < tail)
			{
				int r = queue[head++];
				int cx = RegionX(r), cy = RegionY(r);
				const int nx[4] = { cx + 1, cx - 1, cx, cx }, ny[4] = { cy, cy, cy + 1, cy - 1 };
				for (int k = 0; k < 4; k++)
				{
					if (nx[k] < 0 || ny[k] < 0 || nx[k] >= RC || ny[k] >= RC) continue;
					int n = ny[k] * RC + nx[k];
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
				if (nx[k] < 0 || ny[k] < 0 || nx[k] >= RC || ny[k] >= RC) continue;
				int n = ny[k] * RC + nx[k];
				if (owner[n] == team && conn[n]) return true;
			}
			return false;
		}

		// 승리 진영 (없으면 NO_TEAM)
		uint8_t Winner() const
		{
			bool l = true, rr = true;
			for (int cy = 0; cy < RC; cy++)
			{
				if (owner[cy * RC + (RC - 2)] != TEAM_L) l = false;
				if (owner[cy * RC + 1] != TEAM_R) rr = false;
			}
			if (l) return TEAM_L;
			if (rr) return TEAM_R;
			return NO_TEAM;
		}

		int Count(uint8_t team) const
		{
			int n = 0;
			for (int r = 0; r < REGIONS; r++) if (owner[r] == team) n++;
			return n;
		}

		// SC_TERRITORY Owner[13]: bit r = 1이면 R 소유
		void Pack(uint8_t bits[13]) const
		{
			memset(bits, 0, 13);
			for (int r = 0; r < REGIONS; r++) if (owner[r] == TEAM_R) bits[r >> 3] |= (uint8_t)(1 << (r & 7));
		}
		void Unpack(const uint8_t bits[13])
		{
			for (int r = 0; r < REGIONS; r++) owner[r] = (bits[r >> 3] >> (r & 7)) & 1 ? TEAM_R : TEAM_L;
		}
	};
}
