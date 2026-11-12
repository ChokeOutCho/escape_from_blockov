#pragma once
// [테스트 전용] linux_harness용 최소 Windows 타입 (실제 빌드에는 쓰지 않음)
#include <cstdint>
#include <chrono>
typedef unsigned long DWORD; typedef void* HANDLE; typedef uintptr_t SOCKET; typedef int BOOL; typedef unsigned short WORD; typedef unsigned char BYTE;
#define INVALID_SOCKET ((SOCKET)~0)
struct OVERLAPPED { uintptr_t a, b; DWORD c, d; HANDLE e; };
struct SRWLOCK { void* p; };
inline void InitializeSRWLock(SRWLOCK*) {}
inline void AcquireSRWLockExclusive(SRWLOCK*) {}
inline void ReleaseSRWLockExclusive(SRWLOCK*) {}
inline void AcquireSRWLockShared(SRWLOCK*) {}
inline void ReleaseSRWLockShared(SRWLOCK*) {}
inline DWORD timeGetTime() { using namespace std::chrono; return (DWORD)duration_cast<milliseconds>(steady_clock::now().time_since_epoch()).count(); }
#define __stdcall

typedef void* LPFN_CONNECTEX;
#include <netinet/in.h>
