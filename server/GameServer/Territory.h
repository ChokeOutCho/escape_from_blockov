#pragma once
////////////////////////////////////////////////////////////////////////
// 진영전 영토 (game-spec 18.2, 18.5, v11 22.2). NetLib 의존 없음 (DummyClient도 사용)
//  - v11: 영토 단위 = 거점 r (WarMapData::Points, map/v11 거점 연결표 13개). 진영 0 = 왼쪽(A, L), 1 = 오른쪽(B, R), 2 = 중립(N)
//  - 본진: WarMapData::BaseL / BaseR (항상 그 진영 소유, 점령 불가, 깃발 없음)
//  - 시작: 거점마다 WarMapData startOwner (points.json owner)
//  - 연결 영토: 본진에서 연결표(adj)를 따라 자기 거점만 밟아 닿는 거점 (중립은 어느 쪽 영토도 아님)
//  - 점령 가능(진영 T): T 소유가 아님(상대 또는 중립) + 본진 아님 + T의 연결 영토와 연결표로 이웃
//  - 승리: 상대 본진과 이웃한 거점(A 기준 북3·중3·남5) 하나라도 소유하면 즉시 (최종 방어전은 아직)
////////////////////////////////////////////////////////////////////////
#include <cstdint>
#include <cstring>
#include "ObstacleMap.h"

namespace War
{
	const int REGIONS = MapConst::Regions;      // 13
	const uint8_t TEAM_L = 0, TEAM_R = 1;
	const uint8_t NEUTRAL = 2;                  // 소유자 없음 (영토 owner 값)
	const uint8_t NO_TEAM = 255;
	const int OWNER_BYTES = 13;                 // SC_TERRITORY Owner[13]
	const int NEUTRAL_BIT_BASE = 56;            // Owner 비트 56+r = 중립 (0~55 = R 소유)
	static_assert(REGIONS <= NEUTRAL_BIT_BASE, "SC_TERRITORY Owner 비트는 거점 56개까지");

	inline bool IsBase(int r) { return r >= 0 && r < REGIONS && WarMapData::Points[r].isBase; }
	inline int BasePoint(uint8_t team) { return team == TEAM_L ? WarMapData::BaseL : WarMapData::BaseR; }
	inline uint8_t Other(uint8_t team) { return team == TEAM_L ? TEAM_R : TEAM_L; }
	inline bool IsTeam(uint8_t owner) { return owner == TEAM_L || owner == TEAM_R; }
	inline int AdjCount(int r) { return WarMapData::Points[r].adjCount; }
	inline int Adj(int r, int k) { return WarMapData::Points[r].adj[k]; }
	inline bool Adjacent(int a, int b)
	{
		for (int k = 0; k < AdjCount(a); k++) if (Adj(a, k) == b) return true;
		return false;
	}

	struct TerritoryMap
	{
		uint8_t owner[REGIONS];

		void Reset()
		{
			for (int r = 0; r < REGIONS; r++) owner[r] = WarMapData::Points[r].startOwner;
			owner[WarMapData::BaseL] = TEAM_L;
			owner[WarMapData::BaseR] = TEAM_R;
		}

		// 진영 team의 연결 영토 (BFS)
		void Connected(uint8_t team, bool out[REGIONS]) const
		{
			for (int r = 0; r < REGIONS; r++) out[r] = false;
			int queue[REGIONS], head = 0, tail = 0;
			int b = BasePoint(team);
			if (owner[b] == team) { out[b] = true; queue[tail++] = b; }
			while (head < tail)
			{
				int r = queue[head++];
				for (int k = 0; k < AdjCount(r); k++)
				{
					int n = Adj(r, k);
					if (out[n] || owner[n] != team) continue;
					out[n] = true;
					queue[tail++] = n;
				}
			}
		}

		// 진영 team이 거점 r을 점령할 수 있는가 (conn = team의 연결 영토)
		bool CapturableBy(uint8_t team, int r, const bool conn[REGIONS]) const
		{
			if (r < 0 || r >= REGIONS || IsBase(r) || owner[r] == team) return false;
			for (int k = 0; k < AdjCount(r); k++)
			{
				int n = Adj(r, k);
				if (owner[n] == team && conn[n]) return true;
			}
			return false;
		}

		// 승리 진영 (없으면 NO_TEAM): 상대 본진과 이웃한 거점을 하나라도 소유
		uint8_t Winner() const
		{
			for (int k = 0; k < AdjCount(WarMapData::BaseR); k++)
				if (owner[Adj(WarMapData::BaseR, k)] == TEAM_L) return TEAM_L;
			for (int k = 0; k < AdjCount(WarMapData::BaseL); k++)
				if (owner[Adj(WarMapData::BaseL, k)] == TEAM_R) return TEAM_R;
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
