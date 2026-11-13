using System.Collections.Generic;
using Blockov.Net;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v8 진영전 상태 (game-spec 18.2~18.6, 18.11, v9 19.1~19.5). 패킷으로 받은 값 + 클라가 다시 계산하는 연결·점령 가능 여부.
    ///  - v9: 구역 7열 x 5행, 인덱스 r = cy*7 + cx (왼쪽 아래 (0,0), 서버와 같음). 화면 표기는 GameSession.RegionNumber(구역 1~35)
    ///  - 본진: L(블루) = cx 0, R(레드) = cx 6 (깃발 없음, 점령 불가). 가운데 열(cx 3)은 중립으로 시작
    ///  - 연결 영토: 본진에서 상하좌우로 자기 구역만 밟아 닿는 구역. 점령 가능 = 내 소유 아님(상대·중립) + 본진 아님 + 내 연결 영토와 맞닿음
    ///  - 승리: 상대 본진 옆 열 구역 하나라도 소유
    /// </summary>
    public static class WarSession
    {
        public const int RX = 7, RY = 5, Regions = RX * RY;
        public const float RegionSize = 150f;
        public const byte FlagIsolated = 0x01, FlagSpawnBlocked = 0x02, FlagProgR = 0x04;
        public const int NeutralBitBase = 56;           // SC_TERRITORY Owner 비트 56+r = 중립

        public struct RegionState
        {
            public byte Progress;       // 0~100 (ProgTeam 쪽으로)
            public byte Attackers, Defenders;   // v9: Attackers = 게이지 진영(ProgTeam) 쪽 영역 안 인원, Defenders = 반대쪽
            public byte Flags;
            public byte ProgTeam;       // v9: 게이지 진영 (Flags bit2). 소유 구역은 항상 상대 진영
            public double IsolateFlipMs, SpawnUnblockMs;    // 서버 시각, 0 = 없음
        }

        public struct WarPoint
        {
            public int Id;
            public int Region;
            public Vector2 Pos;
        }

        public static readonly byte[] Owner = new byte[Regions];
        public static readonly RegionState[] State = new RegionState[Regions];
        public static readonly bool[] ConnL = new bool[Regions], ConnR = new bool[Regions];
        public static readonly List<WarPoint> Flags = new List<WarPoint>();      // 구역마다 1개 (본진 제외)
        public static readonly List<WarPoint> SpawnPoints = new List<WarPoint>(); // Id = 서버 거점 번호
        static readonly int[] s_flagOfRegion = new int[Regions];

        public static bool Known { get; private set; }
        public static byte WarStateValue { get; private set; }     // 0 진행, 1 결과
        public static byte Winner { get; private set; } = 255;
        public static double StateEndMs { get; private set; }
        public static uint WarId { get; private set; } = 1;
        public static int TeamCountL { get; private set; }
        public static int TeamCountR { get; private set; }

        public struct WarResult { public byte Winner; public uint DurationSec; public uint MvpL, MvpR; public string MvpLName, MvpRName; public uint MvpLScore, MvpRScore; }
        public static WarResult? LastResult { get; private set; }

        /// <summary>영토 변화 알림 (TerritoryManager가 화면 공지로)</summary>
        public static event System.Action<int, byte, byte> RegionOwnerChanged;   // region, old, new

        public static void Reset()
        {
            Known = false;
            for (int r = 0; r < Regions; r++) { Owner[r] = StartOwner(r); State[r] = default; s_flagOfRegion[r] = -1; }
            Flags.Clear();
            SpawnPoints.Clear();
            WarStateValue = 0; Winner = 255; StateEndMs = 0;
            LastResult = null;
            TeamCountL = TeamCountR = 0;
            Recompute();
        }

        public static byte StartOwner(int r)
        {
            int cx = RegionX(r);
            return cx * 2 + 1 < RX ? GameSession.TeamL : (cx * 2 + 1 > RX ? GameSession.TeamR : GameSession.TeamNeutral);
        }
        public static int RegionX(int r) => r % RX;
        public static int RegionY(int r) => r / RX;
        public static bool IsBase(int r) { int cx = RegionX(r); return cx == 0 || cx == RX - 1; }
        public static bool IsTeam(byte owner) => owner == GameSession.TeamL || owner == GameSession.TeamR;
        public static int RegionOf(Vector2 p)
        {
            int cx = Mathf.Clamp(Mathf.FloorToInt(p.x / RegionSize), 0, RX - 1), cy = Mathf.Clamp(Mathf.FloorToInt(p.y / RegionSize), 0, RY - 1);
            return cy * RX + cx;
        }
        public static Vector2 RegionMin(int r) => new Vector2(RegionX(r) * RegionSize, RegionY(r) * RegionSize);
        /// <summary>화면 표기 "구역 37"</summary>
        public static string Label(int r) => $"구역 {GameSession.RegionNumber(RegionX(r) * GameSession.RegionSectors, RegionY(r) * GameSession.RegionSectors)}";

        public static bool[] Conn(byte team) => team == GameSession.TeamL ? ConnL : ConnR;
        public static bool IsConnected(int r) => IsTeam(Owner[r]) && Conn(Owner[r])[r];

        public static bool CapturableBy(byte team, int r)
        {
            if (r < 0 || r >= Regions || IsBase(r) || Owner[r] == team) return false;
            var conn = Conn(team);
            int cx = RegionX(r), cy = RegionY(r);
            if (cx + 1 < RX && Owner[r + 1] == team && conn[r + 1]) return true;
            if (cx - 1 >= 0 && Owner[r - 1] == team && conn[r - 1]) return true;
            if (cy + 1 < RY && Owner[r + RX] == team && conn[r + RX]) return true;
            if (cy - 1 >= 0 && Owner[r - RX] == team && conn[r - RX]) return true;
            return false;
        }

        /// <summary>어느 진영이든 점령 가능한 구역 (에어드랍·화면 표시 기준)</summary>
        public static bool Contested(int r) => CapturableBy(GameSession.TeamL, r) || CapturableBy(GameSession.TeamR, r);

        /// <summary>
        /// v10.2 점령 게이지 색 (20.15): 진영 소유 구역을 상대가 점령하는 첫 단계(소유 → 중립)는 중립색,
        /// 중립 구역을 점령하는 단계(중립 → 소유)는 게이지 진영색
        /// </summary>
        public static Color GaugeColor(int r)
        {
            byte owner = Owner[r], prog = State[r].ProgTeam;
            bool toNeutral = owner != GameSession.TeamNeutral && owner != prog;
            return toNeutral ? GameSession.ColorNeutral : GameSession.TeamColor(prog);
        }

        public static int CountOwned(byte team) { int n = 0; for (int r = 0; r < Regions; r++) if (Owner[r] == team) n++; return n; }

        public static bool TryFlag(int r, out WarPoint f)
        {
            int i = r >= 0 && r < Regions ? s_flagOfRegion[r] : -1;
            f = i >= 0 ? Flags[i] : default;
            return i >= 0;
        }

        /// <summary>부활 거점을 지금 쓸 수 있는가 (서버 SpawnPointUsable과 같은 규칙, 18.4)</summary>
        public static bool SpawnUsable(int spawnId, byte team, double serverNow)
        {
            if (spawnId < 0 || spawnId >= SpawnPoints.Count) return false;
            int r = SpawnPoints[spawnId].Region;
            if (Owner[r] != team) return false;
            if (IsBase(r)) return true;
            if (!Conn(team)[r]) return false;
            var s = State[r];
            if (s.Progress > 0 && s.Attackers > 0) return false;
            if (s.SpawnUnblockMs > 0 && s.SpawnUnblockMs > serverNow) return false;
            return true;
        }

        static void Recompute()
        {
            Bfs(GameSession.TeamL, ConnL);
            Bfs(GameSession.TeamR, ConnR);
        }

        static void Bfs(byte team, bool[] outConn)
        {
            for (int r = 0; r < Regions; r++) outConn[r] = false;
            var q = new Queue<int>();
            int bc = team == GameSession.TeamL ? 0 : RX - 1;
            for (int cy = 0; cy < RY; cy++) { int r = cy * RX + bc; if (Owner[r] == team) { outConn[r] = true; q.Enqueue(r); } }
            while (q.Count > 0)
            {
                int r = q.Dequeue();
                int cx = RegionX(r), cy = RegionY(r);
                void Visit(int n) { if (!outConn[n] && Owner[n] == team) { outConn[n] = true; q.Enqueue(n); } }
                if (cx + 1 < RX) Visit(r + 1);
                if (cx - 1 >= 0) Visit(r - 1);
                if (cy + 1 < RY) Visit(r + RX);
                if (cy - 1 >= 0) Visit(r - RX);
            }
        }

        ////////////////////////////////////////////////////////////////
        // 패킷
        ////////////////////////////////////////////////////////////////
        public static void ReadTerritory(PacketReader r)
        {
            WarStateValue = r.ReadByte();
            Winner = r.ReadByte();
            StateEndMs = r.ReadUInt32();
            var bits = new byte[13];
            for (int i = 0; i < 13; i++) bits[i] = r.ReadByte();
            bool first = !Known;
            for (int reg = 0; reg < Regions; reg++)
            {
                int nb = NeutralBitBase + reg;
                byte o = ((bits[nb >> 3] >> (nb & 7)) & 1) != 0 ? GameSession.TeamNeutral
                       : ((bits[reg >> 3] >> (reg & 7)) & 1) != 0 ? GameSession.TeamR : GameSession.TeamL;
                byte old = Owner[reg];
                Owner[reg] = o;
                if (!first && old != o) RegionOwnerChanged?.Invoke(reg, old, o);
            }
            Known = true;
            if (WarStateValue == 0) LastResult = null;
            Recompute();
        }

        public static void ReadCaptureState(PacketReader r)
        {
            int n = r.ReadByte();
            for (int i = 0; i < n; i++)
            {
                int reg = r.ReadByte();
                byte prog = r.ReadByte(), holders = r.ReadByte(), flags = r.ReadByte();
                uint iso = r.ReadUInt32(), unblock = r.ReadUInt32();
                if (reg >= Regions) continue;
                byte pt = (flags & FlagProgR) != 0 ? GameSession.TeamR : GameSession.TeamL;
                if (IsTeam(Owner[reg])) pt = Owner[reg] == GameSession.TeamL ? GameSession.TeamR : GameSession.TeamL;
                State[reg] = new RegionState { Progress = prog, Attackers = (byte)(holders >> 4), Defenders = (byte)(holders & 15), Flags = flags, ProgTeam = pt, IsolateFlipMs = iso, SpawnUnblockMs = unblock };
            }
        }

        public static void ReadWarPoints(PacketReader r)
        {
            byte kind = r.ReadByte();
            int start = r.ReadByte();
            int n = r.ReadByte();
            var list = kind == 1 ? Flags : SpawnPoints;
            if (start == 0) { list.Clear(); if (kind == 1) for (int i = 0; i < Regions; i++) s_flagOfRegion[i] = -1; }
            for (int i = 0; i < n; i++)
            {
                int reg = r.ReadByte();
                float x = r.ReadFloat(), z = r.ReadFloat();
                var p = new WarPoint { Id = list.Count, Region = reg, Pos = new Vector2(x, z) };
                list.Add(p);
                if (kind == 1 && reg < Regions) s_flagOfRegion[reg] = p.Id;
            }
        }

        public static void ReadTeamCount(PacketReader r)
        {
            TeamCountL = r.ReadUInt16();
            TeamCountR = r.ReadUInt16();
        }

        public static void ReadWarResult(PacketReader r)
        {
            var w = new WarResult { Winner = r.ReadByte(), DurationSec = r.ReadUInt32() };
            w.MvpL = r.ReadUInt32(); w.MvpLName = r.ReadName(); w.MvpLScore = r.ReadUInt32();
            w.MvpR = r.ReadUInt32(); w.MvpRName = r.ReadName(); w.MvpRScore = r.ReadUInt32();
            LastResult = w;
            Stats = null;
        }

        /// <summary>v10 결과창 통계 (SC_WAR_STATS, game-spec 20.7)</summary>
        public sealed class StatsEntry { public string Name; public int Kills, Caps; public uint Damage; }
        public sealed class WarStats
        {
            public uint[] Kills = new uint[2], Captures = new uint[2];
            public List<StatsEntry>[] Top = { new List<StatsEntry>(), new List<StatsEntry>() };
            public int MyKills, MyCaps; public uint MyDamage;
        }
        public static WarStats Stats { get; private set; }
        public static void ReadWarStats(PacketReader r)
        {
            var s = new WarStats();
            s.Kills[0] = r.ReadUInt32(); s.Kills[1] = r.ReadUInt32();
            s.Captures[0] = r.ReadUInt32(); s.Captures[1] = r.ReadUInt32();
            int n0 = r.ReadByte(), n1 = r.ReadByte();
            for (int k = 0; k < 2; k++)
                for (int i = 0; i < (k == 0 ? n0 : n1); i++)
                    s.Top[k].Add(new StatsEntry { Name = r.ReadName(), Kills = r.ReadUInt16(), Caps = r.ReadUInt16(), Damage = r.ReadUInt32() });
            s.MyKills = r.ReadUInt16(); s.MyCaps = r.ReadUInt16(); s.MyDamage = r.ReadUInt32();
            Stats = s;
        }

        public static void OnWarReset(PacketReader r)
        {
            WarId = r.ReadUInt32();
            for (int i = 0; i < Regions; i++) State[i] = default;
            LastResult = null;
            Stats = null;
        }
    }
}
