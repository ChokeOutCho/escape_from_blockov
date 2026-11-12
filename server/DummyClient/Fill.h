#pragma once
#include "Common.h"
#include "Dummy.h"

// fill 조절기가 더미 배열에 접근하는 창구 (main.cpp: g_dummies, 하네스: 벡터)
struct FillHost
{
	virtual int Allocated() = 0;
	virtual Dummy* At(int i) = 0;
	virtual bool Grow() = 0;        // 더미 1명 더 만들기 (실패하면 false)
	virtual ~FillHost() {}
};

void FillControl(FillHost& host, uint32_t now);
extern int g_fillMine[2];
extern int g_fillParty, g_botCount;
