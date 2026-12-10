using Blockov.Net;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v14 생존전 상태 (game-spec 26장). 서버 SC_BR_STATE · SC_BR_START · SC_ZONE · SC_BR_RESULT 를 받아 둔다.
    /// 연출·HUD는 BrManager, 판정은 모두 서버.
    /// </summary>
    public static class BrSession
    {
        public const byte PhaseLobby = 0, PhasePlane = 1, PhaseRunning = 2, PhaseEnd = 3;
        public const float FallHeight = 40f;        // 낙하 연출 시작 높이 (판정 없음)
        public const float PlaneHeight = 30f;       // 비행기 연출 높이

        // SC_BR_STATE
        public static bool Known;
        public static byte Phase;
        public static double PhaseEndMs;            // 대기실: 시작 시각(0 = 카운트다운 전), 결과: 대기실로 가는 시각
        public static int Alive, Total, Humans;
        public static uint MatchId;

        // SC_BR_START (비행 경로)
        public static bool PlaneKnown;
        public static double StartMs;
        public static Vector2 PlaneA, PlaneB;
        public static float PlaneSpeed = 30f;
        public static float FallSeconds = 10f;
        public static double PlaneEndMs => StartMs + (PlaneB - PlaneA).magnitude / Mathf.Max(1f, PlaneSpeed) * 1000.0;

        // 나 (비행기 안 · 낙하 중)
        public static bool InPlane;
        public static bool Falling;
        public static double LandAtMs;

        // SC_ZONE
        public static byte Stage = NetConst.ZoneNone;
        public static Vector2 ZoneC, ZoneN;
        public static float ZoneR, ZoneNR;
        public static double ShrinkStartMs, ShrinkEndMs;
        public static float Dps;
        public static bool ZoneActive => Stage != NetConst.ZoneNone;

        // SC_BR_RESULT (내 결과)
        public static bool HasResult;
        public static bool ResultPanelOpen;
        public static int Rank, ResultTotal, ResultKills;
        public static uint ResultDamage, SurviveMs, KillerId;
        public static string KillerName = "";

        public static void Reset()
        {
            Known = false;
            Phase = PhaseLobby;
            PhaseEndMs = 0;
            Alive = Total = Humans = 0;
            MatchId = 0;
            PlaneKnown = false;
            InPlane = Falling = false;
            Stage = NetConst.ZoneNone;
            HasResult = ResultPanelOpen = false;
        }

        static double Near(uint t)
        {
            var net = NetworkManager.Instance;
            double now = net != null ? net.EstServerNow : 0;
            return now + (int)(t - (uint)(long)now);
        }

        public static void ReadState(PacketReader r)
        {
            Phase = r.ReadByte();
            uint end = r.ReadUInt32();
            PhaseEndMs = end != 0 ? Near(end) : 0;
            Alive = r.ReadByte();
            Total = r.ReadByte();
            Humans = r.ReadByte();
            MatchId = r.ReadUInt32();
            Known = true;
        }

        public static void ReadStart(PacketReader r)
        {
            MatchId = r.ReadUInt32();
            StartMs = Near(r.ReadUInt32());
            PlaneA = new Vector2(r.ReadFloat(), r.ReadFloat());
            PlaneB = new Vector2(r.ReadFloat(), r.ReadFloat());
            PlaneSpeed = r.ReadFloat();
            FallSeconds = r.ReadUInt16() / 1000f;
            Total = r.ReadByte();
            Alive = Total;
            PlaneKnown = true;
        }

        public static void ReadZone(PacketReader r)
        {
            Stage = r.ReadByte();
            ZoneC = new Vector2(r.ReadFloat(), r.ReadFloat());
            ZoneR = r.ReadFloat();
            ZoneN = new Vector2(r.ReadFloat(), r.ReadFloat());
            ZoneNR = r.ReadFloat();
            uint s = r.ReadUInt32(), e = r.ReadUInt32();
            ShrinkStartMs = s != 0 ? Near(s) : 0;
            ShrinkEndMs = e != 0 ? Near(e) : 0;
            Dps = r.ReadUInt16() / 10f;
        }

        public static void ReadResult(PacketReader r)
        {
            Rank = r.ReadByte();
            ResultTotal = r.ReadByte();
            ResultKills = r.ReadUInt16();
            ResultDamage = r.ReadUInt32();
            SurviveMs = r.ReadUInt32();
            KillerId = r.ReadUInt32();
            KillerName = r.ReadName();
            HasResult = true;
            ResultPanelOpen = true;
        }

        /// <summary>비행기 위치 (서버 BrPlanePos와 같은 식)</summary>
        public static Vector2 PlanePos(double t)
        {
            double span = PlaneEndMs - StartMs;
            float k = span > 0 ? Mathf.Clamp01((float)((t - StartMs) / span)) : 0f;
            return Vector2.Lerp(PlaneA, PlaneB, k);
        }

        /// <summary>시각 t의 자기장 원 (서버 BrZoneAt과 같은 식): 수축 전 = 이번 단계 시작 원, 수축 중 선형 보간</summary>
        public static void ZoneAt(double t, out Vector2 c, out float r)
        {
            if (!ZoneActive || ShrinkStartMs <= 0 || t <= ShrinkStartMs) { c = ZoneC; r = ZoneR; return; }
            double span = ShrinkEndMs - ShrinkStartMs;
            float k = span > 0 ? Mathf.Clamp01((float)((t - ShrinkStartMs) / span)) : 1f;
            c = Vector2.Lerp(ZoneC, ZoneN, k);
            r = Mathf.Lerp(ZoneR, ZoneNR, k);
        }

        public static int SecondsUntil(double ms)
        {
            var net = NetworkManager.Instance;
            if (net == null || ms <= 0) return 0;
            return Mathf.Max(0, Mathf.CeilToInt((float)((ms - net.EstServerNow) / 1000.0)));
        }

        public static string PhaseName(byte p) => p switch
        {
            PhaseLobby => "대기실",
            PhasePlane => "비행기",
            PhaseRunning => "진행 중",
            PhaseEnd => "결과",
            _ => "?",
        };
    }
}
