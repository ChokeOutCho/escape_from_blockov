// [테스트 전용] 높이 필드 공통 테스트 벡터 생성 (game-spec 24장)
//  서버 ObstacleMap::StepMove 결과를 JSON으로 → 클라(HeightField.cs)·더미가 같은 결과를 내는지 확인용
//  빌드(server/GameServer에서): g++ -std=c++20 -I. test/height_vectors_gen.cpp ObstacleMap.cpp -o hvgen
//  실행: ./hvgen ../../map/antarctic/out/obstacles.bmp ../../map/antarctic/out/floor.raw > test/height_vectors.json
#include "ObstacleMap.h"
#include <cstdio>
#include <vector>

struct Case { const char* name; float y, vy; int air; float ax, az, bx, bz, dt, tol; };

int main(int argc, char** argv)
{
	if (argc < 3) { fprintf(stderr, "usage: hvgen obstacles.bmp floor.raw\n"); return 1; }
	ObstacleMap m;
	std::string err;
	if (!m.LoadBmp(argv[1], err)) { fprintf(stderr, "bmp: %s\n", err.c_str()); return 1; }
	if (!m.LoadFloor(argv[2], err)) { fprintf(stderr, "floor: %s\n", err.c_str()); return 1; }
	ObstacleMap::HeightParams hp;   // v17: 7 / 16.33 / 0.4 (game-spec 30장)
	const float r = 0.4f;           // characterRadius 0.5 - 0.1
	// 낮은 엄폐물 (윗면 1.0) 왼쪽 가장자리 L, 오른쪽 가장자리 R, 가운데 z = Z (z 방향 4m)
#ifdef BLOCKOV_MAP_V11
	const float L = 226, R = 232, Z = 375;       // v11 모래주머니 (229,375) 6x4
#else
	const float L = 1034, R = 1046, Z = 955;     // 남극 통신 기지 눈 방벽 (1040,955) 12x4
#endif
	std::vector<Case> cs = {
		{ "ground walk free",            0, 0, 0, L - 6, Z, L - 2, Z, 0.4f, 0 },
		{ "ground into sandbag",         0, 0, 0, L - 1, Z, L + 0.3f, Z, 0.1f, 0 },
		{ "ground into sandbag tol",     0, 0, 0, L - 1, Z, L + 0.3f, Z, 0.1f, 0.3f },
		{ "jump start in place",         0, 7.0f, 1, L - 2, Z, L - 2, Z, 0.1f, 0 },
		{ "rising onto sandbag",         0.8f, 6.5f, 1, L - 1, Z, L + 0.5f, Z, 0.1f, 0 },
		{ "over sandbag",                1.3f, 3.5f, 1, L + 0.5f, Z, L + 2, Z, 0.1f, 0 },
		{ "land on sandbag",             1.4f, -2.5f, 1, L + 3, Z, L + 3.5f, Z, 0.2f, 0 },
		{ "walk on top",                 1.0f, 0, 0, L + 3.5f, Z, L + 5, Z, 0.15f, 0 },
		{ "walk off edge",               1.0f, 0, 0, R - 1, Z, R + 1, Z, 0.2f, 0 },
		{ "falling",                     0.6f, -6, 1, R + 1, Z, R + 2, Z, 0.1f, 0 },
		{ "late jump hits side",         0.3f, -8, 1, L - 1, Z, L + 0.6f, Z, 0.05f, 0 },
		{ "late jump step tol",          0.35f, -2, 1, L - 1, Z, L + 0.6f, Z, 0.05f, 0.3f },
		{ "stand still air 0.25s",       1.0f, 4, 1, L + 4, Z, L + 4, Z, 0.25f, 0 },
		{ "diagonal approach",           0.9f, 5, 1, L - 1, Z - 3, L + 1, Z - 1, 0.1f, 0 },
		{ "edge standing",               1.0f, 0, 0, L + 4, Z + 2.2f, L + 4, Z + 2.25f, 0.05f, 0 },
		{ "zero dt",                     0, 0, 0, L - 2, Z, L - 1.8f, Z, 0, 0 },
	};
	printf("{\n\"params\": {\"jumpVelocity\": %.3f, \"gravity\": %.3f, \"stepHeight\": %.3f, \"radius\": %.3f},\n", hp.jumpVelocity, hp.gravity, hp.stepHeight, r);
	printf("\"floorHash\": %u,\n\"cases\": [\n", m.FloorHash());
	for (size_t i = 0; i < cs.size(); i++)
	{
		const Case& c = cs[i];
		ObstacleMap::VState s{ c.y, c.vy, c.air != 0 };
		float ox = 0, oz = 0;
		bool ok = m.StepMove(s, c.ax, c.az, c.bx, c.bz, c.dt, r, nullptr, hp, c.tol, &ox, &oz);
		printf(" {\"name\": \"%s\", \"in\": {\"y\": %.4f, \"vy\": %.4f, \"air\": %d, \"ax\": %.4f, \"az\": %.4f, \"bx\": %.4f, \"bz\": %.4f, \"dt\": %.4f, \"tol\": %.4f},"
		       " \"out\": {\"ok\": %d, \"y\": %.4f, \"vy\": %.4f, \"air\": %d, \"x\": %.4f, \"z\": %.4f}}%s\n",
		       c.name, c.y, c.vy, c.air, c.ax, c.az, c.bx, c.bz, c.dt, c.tol, ok ? 1 : 0, s.y, s.vy, s.air ? 1 : 0, ox, oz, i + 1 < cs.size() ? "," : "");
	}
	printf("]\n}\n");
	return 0;
}
