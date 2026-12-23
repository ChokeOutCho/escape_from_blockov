using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 런타임 엄폐물 격자 (1m x 1m, v18 남극 맵 1320 x 1320 = 섹터 60m x 22 x 22). 에디터 도구(Blockov/Map/Obstacle Map Importer)가
    /// map/antarctic/out/obstacles.bmp에서 만든 Resources/Map/obstacle_map.bytes(병합된 사각형 목록)를 읽어 비트셋으로 복원한다.
    ///  - Wall: 이동·총알 차단,  Low: 이동만 차단(총알 통과)
    ///  - Dest: 파괴 가능 엄폐물 (game-spec 3.6). 멀쩡하면 이동·총알 차단, 파괴되면 통과
    /// 서버 GameServer/ObstacleMap.cpp와 같은 규칙·같은 해시(FNV-1a)·같은 엄폐물 번호를 사용한다.
    /// </summary>
    public static class ObstacleMap
    {
        public const int SizeX = SectorGrid.DefaultSectorSize * SectorGrid.DefaultSectorCountX;   // 1320
        public const int SizeZ = SectorGrid.DefaultSectorSize * SectorGrid.DefaultSectorCountY;   // 1320
        public const int FileVersion = 4;     // v3: 가로·세로 크기를 따로 (v9), v4: 지형 사각형 (v0.20)
        /// <summary>v0.20 지형 종류 (임포터 TerrainOf와 같음). 판정은 언덕 = Wall, 강 = Low, 다리 = Empty</summary>
        public const byte TerrainHill = 1, TerrainRiver = 2, TerrainBridge = 3;
        public const byte Empty = 0, Low = 1, Wall = 2, Dest = 3;
        public const ushort NoCover = 0xFFFF;
        /// <summary>올라설 수 없는 벽(벽·숲·고지 절벽)의 화면 높이 최소값 (2026-12-11: 낮은 구조물과 헷갈리지 않게, 5 → 7m). 곡사 벽 판정 높이도 이 값 (서버 ObstacleMap::LobWallHeight)</summary>
        public const float BlockingWallMinHeight = 7f;
        public const string ResourcePath = "Map/obstacle_map";

        public struct RectCell
        {
            public byte Type;
            public int X, Z, W, H;
            public ushort Cover;     // Dest만: 엄폐물 id (그 외 NoCover)
        }

        static ulong[] _move;       // Low | Wall | Dest
        static ulong[] _bullet;     // Wall
        static ushort[] _coverOf;   // 셀 → 엄폐물 id + 1 (0 = 없음)
        static bool[] _destroyed;   // 엄폐물 id별 파괴 여부 (SC_COVER_STATE)
        static bool _loadTried;

        /// <summary>엄폐물 id별 최대 체력</summary>
        public static byte[] CoverMaxHp { get; private set; } = new byte[0];
        /// <summary>엄폐물 id별 사각형 목록 (CoverManager가 상자를 만든다)</summary>
        public static List<RectCell>[] CoverRects { get; private set; } = new List<RectCell>[0];
        public static int CoverCount => CoverMaxHp.Length;

        public static bool Loaded { get; private set; }
        public static uint Hash { get; private set; }
        public static List<RectCell> Rects { get; } = new List<RectCell>();
        /// <summary>v0.20 지형 사각형 (Type = TerrainHill/River/Bridge, 미니맵용)</summary>
        public static List<RectCell> TerrainRects { get; } = new List<RectCell>();

        public static void EnsureLoaded()
        {
            if (_loadTried) return;
            _loadTried = true;
            // v13 바닥 높이 (game-spec 24장): Resources/Map/floor_map.bytes (= map/antarctic/out/floor.raw, 임포터가 복사)
            var fa = Resources.Load<TextAsset>(FloorResourcePath);
            if (fa != null) LoadFloor(fa.bytes);
            else Debug.LogWarning("[ObstacleMap] Resources/" + FloorResourcePath + ".bytes 없음 → 올라설 수 있는 칸 없음");
            var ta = Resources.Load<TextAsset>(ResourcePath);
            if (ta == null)
            {
                Debug.LogWarning("[ObstacleMap] Resources/" + ResourcePath + ".bytes 없음 → 엄폐물 없이 실행");
                return;
            }
            try { Load(ta.bytes); }
            catch (Exception e) { Debug.LogException(e); }
        }

        /// <summary>연습장 등 코드로 만든 맵 (게임 맵 대신). 타이틀로 돌아가면 ResetToDefault로 게임 맵을 다시 읽게 한다</summary>
        public static bool Custom { get; private set; }

        public static void LoadCustom(List<RectCell> rects, byte[] floor, uint hash)
        {
            _loadTried = true;
            Custom = true;
            Apply(rects, hash, new byte[0], new List<RectCell>());
            LoadFloor(floor);
        }

        /// <summary>플레이 시작마다: 다음 EnsureLoaded에서 처음부터 다시 읽는다 (PlaySessionReset)</summary>
        internal static void ResetStatics()
        {
            Custom = false;
            _loadTried = false;
            Loaded = false;
            _floor = null;
        }

        /// <summary>코드로 만든 맵을 버리고 다음 EnsureLoaded에서 게임 맵을 다시 읽는다</summary>
        public static void ResetToDefault()
        {
            if (!Custom) return;
            Custom = false;
            _loadTried = false;
            Loaded = false;
            _floor = null;
        }

        public static void Load(byte[] data)
        {
            var rects = ReadRects(data, out uint hash, out byte[] coverHp, out var terrainRects);
            Custom = false;
            Apply(rects, hash, coverHp, terrainRects);
        }

        static void Apply(List<RectCell> rects, uint hash, byte[] coverHp, List<RectCell> terrainRects)
        {
            TerrainRects.Clear();
            TerrainRects.AddRange(terrainRects);
            int words = (SizeX * SizeZ + 63) / 64;
            _move = new ulong[words];
            _bullet = new ulong[words];
            _coverOf = new ushort[SizeX * SizeZ];
            CoverMaxHp = coverHp;
            _destroyed = new bool[coverHp.Length];
            CoverRects = new List<RectCell>[coverHp.Length];
            for (int i = 0; i < coverHp.Length; i++) CoverRects[i] = new List<RectCell>(1);
            Rects.Clear();
            foreach (var r in rects)
            {
                Rects.Add(r);
                bool dest = r.Type == Dest && r.Cover < coverHp.Length;
                if (dest) CoverRects[r.Cover].Add(r);
                for (int z = r.Z; z < r.Z + r.H; z++)
                    for (int x = r.X; x < r.X + r.W; x++)
                    {
                        long i = (long)z * SizeX + x;
                        ulong bit = 1UL << (int)(i & 63);
                        _move[i >> 6] |= bit;
                        if (r.Type == Wall) _bullet[i >> 6] |= bit;
                        if (dest) _coverOf[i] = (ushort)(r.Cover + 1);
                    }
            }
            Hash = hash;
            Loaded = true;
            Debug.Log($"[ObstacleMap] {rects.Count} rects, {coverHp.Length} covers, hash 0x{hash:X8}");
        }

        /// <summary>
        /// obstacle_map.bytes v3: "BKOM" u16 ver(3) u16 sizeX u16 sizeZ u32 hash
        ///   i32 rectCount {u8 type, u16 x,z,w,h, u16 cover}[rectCount]   (cover: Dest의 엄폐물 id, 그 외 0xFFFF)
        ///   i32 coverCount {u8 maxHp}[coverCount]
        ///   v4: i32 terrainCount {u8 kind, u16 x,z,w,h}[terrainCount]
        /// </summary>
        public static List<RectCell> ReadRects(byte[] data, out uint hash, out byte[] coverMaxHp) => ReadRects(data, out hash, out coverMaxHp, out _);

        public static List<RectCell> ReadRects(byte[] data, out uint hash, out byte[] coverMaxHp, out List<RectCell> terrain)
        {
            using var br = new BinaryReader(new MemoryStream(data));
            if (new string(br.ReadChars(4)) != "BKOM") throw new InvalidDataException("obstacle_map: bad magic");
            ushort ver = br.ReadUInt16();
            ushort sx = br.ReadUInt16();
            ushort sz = ver >= 3 ? br.ReadUInt16() : sx;
            if (ver != FileVersion || sx != SizeX || sz != SizeZ) throw new InvalidDataException($"obstacle_map: unsupported ver {ver} size {sx}x{sz} (Blockov/Map 도구로 다시 가져오세요)");
            hash = br.ReadUInt32();
            int count = br.ReadInt32();
            var list = new List<RectCell>(count);
            for (int i = 0; i < count; i++)
                list.Add(new RectCell { Type = br.ReadByte(), X = br.ReadUInt16(), Z = br.ReadUInt16(), W = br.ReadUInt16(), H = br.ReadUInt16(), Cover = br.ReadUInt16() });
            int covers = br.ReadInt32();
            coverMaxHp = br.ReadBytes(covers);
            int tn = br.ReadInt32();
            terrain = new List<RectCell>(tn);
            for (int i = 0; i < tn; i++)
                terrain.Add(new RectCell { Type = br.ReadByte(), X = br.ReadUInt16(), Z = br.ReadUInt16(), W = br.ReadUInt16(), H = br.ReadUInt16(), Cover = NoCover });
            return list;
        }

        ////////////////////////////////////////////////////////////////
        // v13 높이 필드 (game-spec 24장). 서버 ObstacleMap::CanEnter/CircleBlockedAt/FootFloor/StepMove와 같은 공식.
        //  floor: 칸마다 올라설 수 있는 낮은 엄폐물 윗면 높이 (u8, 0.1m, z=0 줄부터). Low 칸 중 floor > 0만 올라설 수 있다.
        //  floor 0인 Low = 물(들어갈 수 없음). 파괴 가능 엄폐물은 올라설 수 없다. 공통 테스트: server/GameServer/test/height_vectors.json
        ////////////////////////////////////////////////////////////////
        public const string FloorResourcePath = "Map/floor_map";
        public struct VState { public float Y, Vy; public bool Air; }
        static byte[] _floor;
        public static bool FloorLoaded => _floor != null;
        public static uint FloorHash { get; private set; }

        public static void LoadFloor(byte[] data)
        {
            if (data == null || data.Length != SizeX * SizeZ) { Debug.LogWarning($"[ObstacleMap] floor_map 크기 {data?.Length} (기대 {SizeX * SizeZ})"); _floor = null; return; }
            _floor = (byte[])data.Clone();
            uint h = 2166136261u;
            for (int i = 0; i < _floor.Length; i++)
            {
                if (_floor[i] > 12) _floor[i] = 12;
                h ^= _floor[i];
                h *= 16777619u;
            }
            FloorHash = h;
        }

        static bool IsLowCell(int x, int z) => Bit(_move, x, z) && !Bit(_bullet, x, z) && CoverAt(x, z) < 0;

        /// <summary>칸 윗면 높이(m). 올라설 수 있는 Low 칸이 아니면 0</summary>
        public static float FloorAt(int x, int z)
        {
            if (_floor == null || x < 0 || z < 0 || x >= SizeX || z >= SizeZ) return 0f;
            byte v = _floor[(long)z * SizeX + x];
            if (v == 0 || !IsLowCell(x, z)) return 0f;
            return v * 0.1f;
        }

        /// <summary>발 높이 y로 칸에 들어갈 수 있는가 (서버 CanEnter)</summary>
        public static bool CanEnter(int x, int z, float y, float tol = 0f)
        {
            if (x < 0 || z < 0 || x >= SizeX || z >= SizeZ) return false;
            if (!Bit(_move, x, z)) return true;                 // 빈 칸
            if (Bit(_bullet, x, z)) return false;              // 벽
            int c = CoverAt(x, z);
            if (c >= 0) return IsDestroyed(c);                 // 파괴 가능: 부서졌을 때만
            float f = FloorAt(x, z);                           // Low
            if (f <= 0f) return false;                         // 물
            return f <= y + GameSession.StepHeight + tol;
        }

        /// <summary>원(x,z,r)이 높이 y에서 막히는가 (서버 CircleBlockedAt)</summary>
        public static bool CircleBlockedAt(float x, float z, float r, float y, float tol = 0f)
        {
            if (!Loaded) return false;
            int x0 = Mathf.FloorToInt(x - r), x1 = Mathf.FloorToInt(x + r);
            int z0 = Mathf.FloorToInt(z - r), z1 = Mathf.FloorToInt(z + r);
            for (int cz = z0; cz <= z1; cz++)
                for (int cx = x0; cx <= x1; cx++)
                {
                    if (CanEnter(cx, cz, y, tol)) continue;
                    float nx = Mathf.Clamp(x, cx, cx + 1), nz = Mathf.Clamp(z, cz, cz + 1);
                    float dx = x - nx, dz = z - nz;
                    if (dx * dx + dz * dz < r * r) return true;
                }
            return false;
        }

        /// <summary>발밑 바닥 = 원(x,z,r)과 겹치는 칸 윗면 높이의 최댓값 (r = 반지름 - 0.1, 서버 FootFloor)</summary>
        public static float FootFloor(float x, float z, float r)
        {
            if (_floor == null) return 0f;
            float best = 0f;
            int x0 = Mathf.FloorToInt(x - r), x1 = Mathf.FloorToInt(x + r);
            int z0 = Mathf.FloorToInt(z - r), z1 = Mathf.FloorToInt(z + r);
            for (int cz = z0; cz <= z1; cz++)
                for (int cx = x0; cx <= x1; cx++)
                {
                    float f = FloorAt(cx, cz);
                    if (f <= best) continue;
                    float nx = Mathf.Clamp(x, cx, cx + 1), nz = Mathf.Clamp(z, cz, cz + 1);
                    float dx = x - nx, dz = z - nz;
                    if (dx * dx + dz * dz < r * r) best = f;
                }
            return best;
        }

        /// <summary>수직 상태 한 조각 진행 (중력, 정확한 포물선)</summary>
        public static void Fall(ref VState s, float dt)
        {
            if (!s.Air) return;
            s.Y += s.Vy * dt - 0.5f * GameSession.Gravity * dt * dt;
            s.Vy -= GameSession.Gravity * dt;
        }

        /// <summary>발밑 바닥 f에 대해 착지·계단 오르기·떨어지기 시작 (서버 StepMove의 조각 끝 처리)</summary>
        public static void Settle(ref VState s, float f)
        {
            if (s.Y < f)
            {
                s.Y = f;
                if (s.Vy <= 0f) { s.Vy = 0f; s.Air = false; }
            }
            else if (!s.Air && s.Y > f + 0.01f) { s.Air = true; s.Vy = 0f; }
        }

        /// <summary>서버 ObstacleMap::StepMove와 같다: a→b(dt초)를 0.25m·0.05초 조각으로 진행. 막히면 false (out = 막히기 직전 위치)</summary>
        public static bool StepMove(ref VState s, Vector2 a, Vector2 b, float dt, float r, float tol, out Vector2 outPos)
        {
            float dx = b.x - a.x, dz = b.y - a.y;
            float len = Mathf.Sqrt(dx * dx + dz * dz);
            if (dt < 0f) dt = 0f;
            int n = Mathf.CeilToInt(len / 0.25f);
            int nt = Mathf.CeilToInt(dt / 0.05f);
            if (nt > n) n = nt;
            if (n < 1) n = 1;
            if (n > 4000) n = 4000;
            float sdt = dt / n;
            float px = a.x, pz = a.y;
            bool ok = true;
            for (int i = 1; i <= n; i++)
            {
                float t = (float)i / n;
                float nx = a.x + dx * t, nz = a.y + dz * t;
                Fall(ref s, sdt);
                if (!CanEnter(Mathf.FloorToInt(nx), Mathf.FloorToInt(nz), s.Y, tol)) { ok = false; break; }
                float f = FootFloor(nx, nz, r);
                if (f > s.Y + GameSession.StepHeight + tol) { ok = false; break; }
                px = nx; pz = nz;
                Settle(ref s, f);
            }
            if (ok && CircleBlockedAt(px, pz, r, s.Y, tol)) ok = false;
            outPos = new Vector2(px, pz);
            return ok;
        }

        /// <summary>v13 곡사 착탄 (서버 LobLanding과 같음): a→b를 0.25m 간격으로 따라가다 벽(Wall) 칸에 닿으면 그 앞 지점. 낮은 엄폐물·파괴 가능·물은 넘어간다</summary>
        /// <summary>곡사 포물선: 시작 = 발 + 1.3m, 끝 = 착탄 칸 바닥 + 0.15m, 꼭대기 높이 = max(2, 거리 × 0.35) (서버와 같음)</summary>
        public const float LobStartHeight = 1.3f, LobEndHeight = 0.15f;
        public static float LobArcHeight(float dist) => Mathf.Max(2f, dist * 0.35f);

        public struct LobHit
        {
            public Vector2 Pos;     // 착탄 2D (벽에 맞았으면 벽면 바로 앞)
            public bool Wall;       // 벽에 맞음
            public float WallY;     // 맞은 높이 (Wall일 때)
        }

        /// <summary>
        /// 곡사 착탄 (2026-12-11, 서버 ObstacleMap::LobLanding과 같은 식): a(발 높이 ay) → b 포물선을 0.25m 간격으로 따라가며
        /// 벽 칸을 BlockingWallMinHeight(7m)보다 낮게 지나면 벽에 맞음(그 앞 지점·맞은 높이), 높게 지나면 넘어간다. 끝까지 가면 마지막 빈 지점.
        /// 유탄은 벽에 맞은 높이에서 폭발, 수류탄은 벽 앞 바닥으로 떨어진다
        /// </summary>
        public static LobHit LobTrace(Vector2 a, Vector2 b, float ay)
        {
            float dx = b.x - a.x, dz = b.y - a.y;
            float len = Mathf.Sqrt(dx * dx + dz * dz);
            int n = Mathf.Min(4000, Mathf.CeilToInt(len / 0.25f));
            var hit = new LobHit { Pos = a };
            if (n <= 0) return hit;
            float y0 = ay + LobStartHeight;
            float y1 = FloorAt(Mathf.FloorToInt(b.x), Mathf.FloorToInt(b.y)) + LobEndHeight;
            float arc = LobArcHeight(len);
            for (int i = 1; i <= n; i++)
            {
                float t = (float)i / n;
                float px = a.x + dx * t, pz = a.y + dz * t;
                if (Loaded && BlocksBullet(Mathf.FloorToInt(px), Mathf.FloorToInt(pz)))     // _bullet = Wall만
                {
                    float y = y0 + (y1 - y0) * t + 4f * arc * t * (1f - t);
                    if (y < BlockingWallMinHeight) { hit.Wall = true; hit.WallY = y; return hit; }     // 벽에 맞음
                    continue;                                                                       // 넘어감
                }
                hit.Pos = new Vector2(px, pz);
            }
            return hit;
        }

        public static Vector2 LobLanding(Vector2 a, Vector2 b, float ay) => LobTrace(a, b, ay).Pos;

        // ---- v15 탄 높이 (game-spec 27장, 서버 ObstacleMap과 같은 값·식) ----
        public const float MuzzleHeight = 1.3f;                     // 탄 출발 = 발 + 1.3m
        public const float BodyBelow = 0.3f, BodyAbove = 2.3f;      // 몸통 판정 = [발 - 0.3, 발 + 2.3]
        public const int SlopeMax = 60;                             // Slope(int8, tan × 100) 범위 ±60

        /// <summary>
        /// 탄 높이(y0 + slope × d)가 칸 윗면(올라설 수 있는 낮은 칸 = 바닥 높이, 그 밖 0)보다 낮아지는 첫 수평 거리 (0.1m 단위).
        /// 벽·파괴 가능 엄폐물은 보지 않는다(RaycastBullet). 멈추지 않으면 maxDist. 서버 ObstacleMap::BulletGroundStop과 같은 식
        /// </summary>
        public static float BulletGroundStop(Vector2 a, Vector2 dir, float y0, float slope, float maxDist)
        {
            if (!Loaded) return maxDist;
            for (float d = 0.1f; d < maxDist; d += 0.1f)
            {
                float y = y0 + slope * d;
                float top = FloorAt(Mathf.FloorToInt(a.x + dir.x * d), Mathf.FloorToInt(a.y + dir.y * d));
                if (y < top) return d;
            }
            return maxDist;
        }

        /// <summary>셀의 엄폐물 id (없으면 -1)</summary>
        public static int CoverAt(int x, int z)
        {
            if (_coverOf == null || x < 0 || z < 0 || x >= SizeX || z >= SizeZ) return -1;
            return _coverOf[(long)z * SizeX + x] - 1;
        }

        public static bool IsDestroyed(int cover) => _destroyed != null && cover >= 0 && cover < _destroyed.Length && _destroyed[cover];

        public static void SetDestroyed(int cover, bool destroyed)
        {
            if (_destroyed != null && cover >= 0 && cover < _destroyed.Length) _destroyed[cover] = destroyed;
        }

        /// <summary>총알이 막히는 셀인가: 벽 또는 멀쩡한 파괴 가능 엄폐물</summary>
        static bool BulletBlockedAt(int x, int z, out int cover)
        {
            cover = -1;
            if (BlocksBullet(x, z)) return true;
            int c = CoverAt(x, z);
            if (c < 0 || IsDestroyed(c)) return false;
            cover = c;
            return true;
        }

        static bool Bit(ulong[] set, int x, int z)
        {
            if (x < 0 || z < 0 || x >= SizeX || z >= SizeZ) return true;  // 월드 밖 = 막힘
            if (set == null) return false;
            long i = (long)z * SizeX + x;
            return (set[i >> 6] & (1UL << (int)(i & 63))) != 0;
        }

        /// <summary>이동 차단: 벽·낮은 엄폐물·멀쩡한 파괴 가능 엄폐물 (파괴된 엄폐물은 통과, game-spec 3.6)</summary>
        public static bool BlocksMove(int x, int z)
        {
            if (!Bit(_move, x, z)) return false;
            if (_destroyed == null || x < 0 || z < 0 || x >= SizeX || z >= SizeZ) return true;
            int c = _coverOf[(long)z * SizeX + x] - 1;
            return c < 0 || !_destroyed[c];
        }
        public static bool BlocksBullet(int x, int z) => Bit(_bullet, x, z);

        /// <summary>원(x,z,r)이 이동 차단 셀과 겹치는가 (서버 CircleBlocked와 동일)</summary>
        public static bool CircleBlocked(float x, float z, float r)
        {
            if (!Loaded) return false;
            int x0 = Mathf.FloorToInt(x - r), x1 = Mathf.FloorToInt(x + r);
            int z0 = Mathf.FloorToInt(z - r), z1 = Mathf.FloorToInt(z + r);
            for (int cz = z0; cz <= z1; cz++)
                for (int cx = x0; cx <= x1; cx++)
                {
                    if (!BlocksMove(cx, cz)) continue;
                    float nx = Mathf.Clamp(x, cx, cx + 1), nz = Mathf.Clamp(z, cz, cz + 1);
                    float dx = x - nx, dz = z - nz;
                    if (dx * dx + dz * dz < r * r) return true;
                }
            return false;
        }

        /// <summary>
        /// 총알 선분 a→b가 처음 들어가는 차단 셀(벽 또는 멀쩡한 파괴 가능 엄폐물)까지의 비율 t(0~1). 막히지 않으면 2.
        /// </summary>
        public static float RaycastBullet(Vector2 a, Vector2 b) => RaycastBullet(a, b, out _);

        /// <summary>RaycastBullet + 막은 셀이 파괴 가능 엄폐물이면 그 id (벽이거나 막히지 않으면 -1)</summary>
        public static float RaycastBullet(Vector2 a, Vector2 b, out int cover)
        {
            cover = -1;
            if (!Loaded) return 2f;
            int cx = Mathf.FloorToInt(a.x), cz = Mathf.FloorToInt(a.y);
            int ex = Mathf.FloorToInt(b.x), ez = Mathf.FloorToInt(b.y);
            float dx = b.x - a.x, dz = b.y - a.y;
            int stepX = dx > 0 ? 1 : (dx < 0 ? -1 : 0);
            int stepZ = dz > 0 ? 1 : (dz < 0 ? -1 : 0);
            const float INF = 1e30f;
            float tDeltaX = stepX != 0 ? Mathf.Abs(1f / dx) : INF;
            float tDeltaZ = stepZ != 0 ? Mathf.Abs(1f / dz) : INF;
            float tMaxX = stepX > 0 ? (cx + 1 - a.x) / dx : (stepX < 0 ? (a.x - cx) / -dx : INF);
            float tMaxZ = stepZ > 0 ? (cz + 1 - a.y) / dz : (stepZ < 0 ? (a.y - cz) / -dz : INF);
            float tEnter = 0f;
            for (int guard = 0; guard < 20000; guard++)
            {
                if (BulletBlockedAt(cx, cz, out cover)) return tEnter;
                if (cx == ex && cz == ez) return 2f;
                if (tMaxX < tMaxZ) { if (tMaxX > 1f) return 2f; tEnter = tMaxX; cx += stepX; tMaxX += tDeltaX; }
                else { if (tMaxZ > 1f) return 2f; tEnter = tMaxZ; cz += stepZ; tMaxZ += tDeltaZ; }
            }
            return tEnter;
        }

        /// <summary>전체 맵 미니맵 텍스처 (px x pz). 한 픽셀 = SizeX/px m, 칸 안에 엄폐물이 있으면 표시</summary>
        public static Texture2D BuildMinimap(int px, int pz)
        {
            var tex = new Texture2D(px, pz, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var cols = new Color32[px * pz];
            var ground = new Color32(118, 142, 160, 255);     // v18 남극: 얼음 (흰 글자가 읽히게 중간 밝기)
            var gridLine = new Color32(129, 153, 170, 255);
            var low = new Color32(214, 227, 235, 255);
            var wall = new Color32(30, 38, 48, 255);
            var dest = new Color32(184, 118, 58, 255);     // v8: 진영 빨강과 겹치지 않게 갈색 (18.10)
            var hill = new Color32(98, 84, 58, 255);      // v0.20 지형: 언덕 (벽 판정이지만 벽과 구분)
            var river = new Color32(34, 66, 98, 255);   //   강 (진영 파랑보다 어둡고 탁하게)
            var bridge = new Color32(172, 208, 226, 255); //   다리
            float scale = (float)px / SizeX;
            // 섹터(50m)마다 격자선 (전체 맵에 섹터 번호를 함께 표시)
            int pmax = Mathf.Max(px, pz);
            var sectorOf = new int[pmax];
            for (int i = 0; i < pmax; i++) sectorOf[i] = Mathf.FloorToInt(i / scale / SectorGrid.DefaultSectorSize);
            for (int y = 0; y < pz; y++)
                for (int x = 0; x < px; x++)
                {
                    bool line = (x > 0 && sectorOf[x] != sectorOf[x - 1]) || (y > 0 && sectorOf[y] != sectorOf[y - 1]);
                    cols[y * px + x] = line ? gridLine : ground;
                }
            foreach (var type in new[] { Low, Dest, Wall })
                foreach (var r in Rects)
                {
                    if (r.Type != type) continue;
                    int x0 = Mathf.FloorToInt(r.X * scale), x1 = Mathf.Max(x0, Mathf.FloorToInt((r.X + r.W - 1) * scale));
                    int z0 = Mathf.FloorToInt(r.Z * scale), z1 = Mathf.Max(z0, Mathf.FloorToInt((r.Z + r.H - 1) * scale));
                    for (int z = z0; z <= z1 && z < pz; z++)
                        for (int x = x0; x <= x1 && x < px; x++)
                            cols[z * px + x] = type == Wall ? wall : type == Dest ? dest : low;
                }
            // 지형은 판정 셀(언덕 = 벽, 강 = 낮은 엄폐물) 위에 덮어 칠한다
            foreach (var r in TerrainRects)
            {
                var c = r.Type == TerrainHill ? hill : r.Type == TerrainRiver ? river : bridge;
                int x0 = Mathf.FloorToInt(r.X * scale), x1 = Mathf.Max(x0, Mathf.FloorToInt((r.X + r.W - 1) * scale));
                int z0 = Mathf.FloorToInt(r.Z * scale), z1 = Mathf.Max(z0, Mathf.FloorToInt((r.Z + r.H - 1) * scale));
                for (int z = z0; z <= z1 && z < pz; z++)
                    for (int x = x0; x <= x1 && x < px; x++)
                        cols[z * px + x] = c;
            }
            tex.SetPixels32(cols);
            tex.Apply(false, true);
            return tex;
        }
    }
}
