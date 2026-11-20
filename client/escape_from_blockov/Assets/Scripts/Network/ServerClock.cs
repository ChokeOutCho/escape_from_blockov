using System;

namespace Blockov.Net
{
    /// <summary>
    /// 서버 시각 추정 (game-spec 9.2).
    ///  - SC_PONG마다 rtt = now - ClientTimeMs, offsetSample = ServerTimeMs + rtt/2 - now
    ///  - 최근 8개 중 RTT가 가장 작은 샘플의 offset을 목표로 삼고, 초당 50ms 이내로 완만히 보정
    ///  - EstServerNow = localNow + offset,  ViewTimeMs = EstServerNow - InterpDelay
    ///  - v12 (game-spec 23장): 원격 스냅샷 시각 = 보낸 클라의 EstServerNow(서버 검증값). InterpDelay는 고정값이 아니라
    ///    받은 SC_MOVE의 지연(받은 순간 EstServerNow - 스냅샷 시각) 95백분위 + 전송 간격 여유로 자동 조정한다 (100~350ms, 완만히).
    /// </summary>
    public sealed class ServerClock
    {
        /// <summary>원격 캐릭터 렌더 지연 (ms). 화면의 원격 캐릭터 = 서버 시각 EstServerNow - InterpDelayMs</summary>
        public static double InterpDelayMs { get; private set; } = InterpInitialMs;

        const double InterpInitialMs = 150;
        const double InterpMinMs = 100;
        const double InterpMaxMs = 350;
        const double InterpSendMarginMs = 135;     // CS_MOVE 전송 간격(100ms, 프레임 단위라 최대 ~117ms) + 여유
        const double InterpRaisePerSec = 60;       // 늘릴 때 초당 최대 (원격이 잠깐 6% 느리게 보임)
        const double InterpLowerPerSec = 15;       // 줄일 때 초당 최대
        const double InterpRetargetMs = 500;
        const int LagWindow = 64;
        readonly double[] _lag = new double[LagWindow];
        readonly double[] _lagSorted = new double[LagWindow];
        int _lagCount, _lagIndex;
        double _interpTarget = InterpInitialMs;
        double _lastInterpLocal = -1, _nextRetargetLocal;

        /// <summary>원격 스냅샷 수신 시: lagMs = 받은 순간 EstServerNow - 스냅샷 시각</summary>
        public void ObserveRemoteLag(double lagMs)
        {
            if (double.IsNaN(lagMs) || lagMs < -50 || lagMs > 2000) return;
            _lag[_lagIndex] = Math.Max(0, lagMs);
            _lagIndex = (_lagIndex + 1) % LagWindow;
            if (_lagCount < LagWindow) _lagCount++;
        }

        /// <summary>최근 원격 지연 95백분위 (표본 없으면 -1)</summary>
        public double RemoteLagP95Ms { get; private set; } = -1;

        void AdvanceInterp(double localNowMs)
        {
            if (_lastInterpLocal < 0) { _lastInterpLocal = localNowMs; _nextRetargetLocal = localNowMs + InterpRetargetMs; return; }
            double dt = Math.Max(0, (localNowMs - _lastInterpLocal) / 1000.0);
            _lastInterpLocal = localNowMs;
            if (localNowMs >= _nextRetargetLocal)
            {
                _nextRetargetLocal = localNowMs + InterpRetargetMs;
                if (_lagCount >= 8)
                {
                    Array.Copy(_lag, _lagSorted, _lagCount);
                    Array.Sort(_lagSorted, 0, _lagCount);
                    RemoteLagP95Ms = _lagSorted[Math.Min(_lagCount - 1, (int)(_lagCount * 0.95))];
                    _interpTarget = Math.Max(InterpMinMs, Math.Min(InterpMaxMs, RemoteLagP95Ms + InterpSendMarginMs));
                }
            }
            double diff = _interpTarget - InterpDelayMs;
            double step = (diff > 0 ? InterpRaisePerSec : InterpLowerPerSec) * Math.Min(dt, 0.1);
            InterpDelayMs = Math.Abs(diff) <= step ? _interpTarget : InterpDelayMs + Math.Sign(diff) * step;
        }
        const int Window = 8;
        const double MaxSlewPerSec = 50.0;
        const double SnapThresholdMs = 1000.0;

        readonly int[] _rtt = new int[Window];
        readonly double[] _offset = new double[Window];
        int _count, _index;

        double _currentOffset;
        double _targetOffset;
        bool _initialized;
        double _lastAdvanceLocal;

        public bool IsSynced => _count > 0;
        public double OffsetMs => _currentOffset;

        public void Reset()
        {
            _count = _index = 0;
            _initialized = false;
            _currentOffset = _targetOffset = 0;
            _lagCount = _lagIndex = 0;
            _interpTarget = InterpDelayMs = InterpInitialMs;
            _lastInterpLocal = -1;
            RemoteLagP95Ms = -1;
        }

        /// <summary>SC_ENTER_GAME의 ServerTimeMs로 초기값 설정 (RTT 모름 → 편도 0 가정)</summary>
        public void InitFromServerTime(uint serverTimeMs, double localNowMs)
        {
            _currentOffset = _targetOffset = serverTimeMs - localNowMs;
            _initialized = true;
            _lastAdvanceLocal = localNowMs;
        }

        public void AddSample(int rttMs, uint serverTimeMs, double localNowMs)
        {
            double sample = serverTimeMs + rttMs / 2.0 - localNowMs;
            _rtt[_index] = rttMs;
            _offset[_index] = sample;
            _index = (_index + 1) % Window;
            if (_count < Window) _count++;

            int best = 0;
            for (int i = 1; i < _count; i++)
                if (_rtt[i] < _rtt[best]) best = i;
            _targetOffset = _offset[best];

            if (!_initialized || _count == 1 || Math.Abs(_targetOffset - _currentOffset) > SnapThresholdMs)
            {
                _currentOffset = _targetOffset;
                _initialized = true;
            }
            _lastAdvanceLocal = localNowMs;
        }

        /// <summary>매 프레임 호출: offset을 목표로 초당 50ms 이내로 이동</summary>
        public void Advance(double localNowMs)
        {
            AdvanceInterp(localNowMs);
            double dt = Math.Max(0, (localNowMs - _lastAdvanceLocal) / 1000.0);
            _lastAdvanceLocal = localNowMs;
            double maxStep = MaxSlewPerSec * dt;
            double diff = _targetOffset - _currentOffset;
            if (Math.Abs(diff) <= maxStep) _currentOffset = _targetOffset;
            else _currentOffset += Math.Sign(diff) * maxStep;
        }

        public double EstServerNow(double localNowMs) => localNowMs + _currentOffset;

        /// <summary>화면에 그려지는 원격 캐릭터의 서버 시각 (CS_FIRE ViewTimeMs)</summary>
        public uint ViewTimeMs(double localNowMs) => (uint)(long)(EstServerNow(localNowMs) - InterpDelayMs);
    }
}
