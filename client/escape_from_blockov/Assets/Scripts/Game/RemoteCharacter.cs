using System.Collections.Generic;
using Blockov.Net;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 원격 캐릭터 (game-spec 12.2): 스냅샷(수신 시 EstServerNow 기준 시각)을 버퍼에 쌓고
    /// 렌더 시각 EstServerNow - InterpDelay로 보간한다. v12: 스냅샷 시각 = 보낸 클라가 찍은 시각(서버 검증), InterpDelay는 받은 지연에 맞춰 자동 조정(ServerClock). 스냅샷이 부족하면 속도로 최대 200ms 외삽.
    /// 화면에 그려진 위치 = 서버 시각 (EstServerNow - InterpDelay) 의 위치 → CS_FIRE의 ViewTime과 일치.
    /// 새 스냅샷이 들어와 렌더 위치가 갑자기 바뀌면(외삽 오차) 그 차이를 오차로 두고 짧게 줄여 없앤다(튐 방지).
    /// </summary>
    public sealed class RemoteCharacter : CharacterView
    {
        struct Snapshot
        {
            public double T;
            public Vector2 Pos;
            public Vector2 Vel;
            public float Aim;
            public float Y;         // v13 발 높이
        }

        const int MaxSnapshots = 32;
        const double MaxExtrapolateMs = 200;
        const float ErrorDecaySec = 0.08f;     // 보정 오차가 1/e로 줄어드는 시간
        const float ErrorSnapDist = 3f;        // 이보다 크면 순간이동으로 보고 바로 맞춘다

        Vector2 _err;                          // 화면 위치 - 보간 위치 (서서히 0으로)
        double _lastRenderTime;
        bool _hasRenderTime;

        readonly List<Snapshot> _snaps = new List<Snapshot>(MaxSnapshots);

        // v13 점프 연출 (game-spec 24장): SC_MOVE.Y(10Hz) 보간 위에 SC_JUMP 시작 시각부터 포물선을 겹친다 (더 높은 쪽)
        double _jumpT = double.NaN;
        float _jumpY;
        bool _jumpShown;
        public void AddJump(double serverTime, float startY) { _jumpT = serverTime; _jumpY = startY; _jumpShown = false; }

        public void AddSnapshot(double serverTime, float x, float z, float vx, float vz, float aim) => AddSnapshot(serverTime, x, z, vx, vz, aim, LastY);

        float LastY => _snaps.Count > 0 ? _snaps[_snaps.Count - 1].Y : 0f;

        public void AddSnapshot(double serverTime, float x, float z, float vx, float vz, float aim, float y)
        {
            bool smooth = _hasRenderTime && _snaps.Count > 0;
            Vector2 before = smooth ? Sample(_lastRenderTime, out _) : Vector2.zero;
            // 순서 보장 (같은 시각이면 최신으로 교체)
            if (_snaps.Count > 0 && serverTime <= _snaps[_snaps.Count - 1].T)
                serverTime = _snaps[_snaps.Count - 1].T + 0.001;
            _snaps.Add(new Snapshot { T = serverTime, Pos = new Vector2(x, z), Vel = new Vector2(vx, vz), Aim = aim, Y = y });
            if (_snaps.Count > MaxSnapshots) _snaps.RemoveAt(0);

            if (smooth)
            {
                _err += before - Sample(_lastRenderTime, out _);
                if (_err.sqrMagnitude > ErrorSnapDist * ErrorSnapDist) _err = Vector2.zero;
            }
        }

        /// <summary>렌더 시각의 발 높이: 스냅샷 Y 보간, 점프 중이면 포물선과 비교해 높은 쪽</summary>
        public float SampleY(double renderTime)
        {
            int n = _snaps.Count;
            float y = 0f;
            if (n > 0)
            {
                if (renderTime <= _snaps[0].T) y = _snaps[0].Y;
                else if (renderTime >= _snaps[n - 1].T) y = _snaps[n - 1].Y;
                else
                    for (int i = n - 2; i >= 0; i--)
                        if (renderTime >= _snaps[i].T)
                        {
                            var a = _snaps[i]; var b = _snaps[i + 1];
                            y = Mathf.Lerp(a.Y, b.Y, (float)((renderTime - a.T) / (b.T - a.T)));
                            break;
                        }
            }
            if (!double.IsNaN(_jumpT))
            {
                float t = (float)((renderTime - _jumpT) / 1000.0);
                float air = 2f * GameSession.JumpVelocity / GameSession.Gravity + 0.3f;
                if (t >= 0f && t <= air)
                {
                    if (!_jumpShown) { _jumpShown = true; PlayJump(); }     // 펭귄 Jump_Up 애니메이션
                    float arc = _jumpY + GameSession.JumpVelocity * t - 0.5f * GameSession.Gravity * t * t;
                    if (arc > y) y = arc;
                }
                else if (t > air) _jumpT = double.NaN;
            }
            return y;
        }

        /// <summary>렌더 시각 직전 스냅샷의 보고 속도 (m/s)</summary>
        Vector2 VelAt(double renderTime)
        {
            for (int i = _snaps.Count - 1; i >= 0; i--)
                if (_snaps[i].T <= renderTime) return _snaps[i].Vel;
            return _snaps.Count > 0 ? _snaps[0].Vel : Vector2.zero;
        }

        float _atWalkSince = -1f;
        /// <summary>
        /// 다른 사람이 슬라이딩 중인가 (패킷에 표시가 없어 움직임으로 안다): 걷기 × 1.15보다 빠르거나,
        /// 걷기보다 느린데 보는 방향 = 가는 방향(슬라이딩은 몸이 정확히 진행 방향). 2 m/s로 출발하므로 속도만으로는 알 수 없다.
        /// 걷기·붕대·조준경 속도로 똑바로 걷는 것과 구분하려고, 시작은 그 속도들이 아닐 때만, 끝은 걷기 속도로 0.3초 넘게 갈 때
        /// </summary>
        bool LooksSliding(double renderTime, float aim)
        {
            var v = VelAt(renderTime);
            float speed = v.magnitude;
            if (speed > GameSession.MoveSpeed * 1.5f)     // v17: 장비로 걷기가 최대 약 1.48배까지 빨라진다 (예전 1.15)
                { _atWalkSince = -1f; return true; }
            if (speed < 0.5f || Mathf.Abs(Mathf.DeltaAngle(Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg, aim)) > (Sliding ? 6f : 0.5f)) return false;
            float walk = GameSession.MoveSpeed * (GameSession.Weapons.TryGetValue(WeaponId, out var w) ? w.MoveMult : 1f);
            bool Near(float s) => Mathf.Abs(speed - s) < walk * 0.02f;
            if (!Sliding) { _atWalkSince = -1f; return speed < walk * 0.95f && !Near(walk * GameSession.BandageMoveMult) && !Near(walk * LocalPlayerController.ScopeMoveMult); }
            if (!Near(walk)) { _atWalkSince = -1f; return true; }
            if (_atWalkSince < 0f) _atWalkSince = Time.time;
            return Time.time - _atWalkSince < 0.3f;
        }

        /// <summary>렌더 시각의 위치 (보간/외삽)</summary>
        public Vector2 Sample(double renderTime, out float aim)
        {
            aim = AimAngle;
            int n = _snaps.Count;
            if (n == 0) return PosXZ;

            if (renderTime <= _snaps[0].T)
            {
                aim = _snaps[0].Aim;
                return _snaps[0].Pos;
            }
            var last = _snaps[n - 1];
            if (renderTime >= last.T)
            {
                double dt = System.Math.Min(renderTime - last.T, MaxExtrapolateMs) / 1000.0;
                aim = last.Aim;
                return last.Pos + last.Vel * (float)dt;
            }
            for (int i = n - 2; i >= 0; i--)
            {
                var a = _snaps[i];
                if (renderTime >= a.T)
                {
                    var b = _snaps[i + 1];
                    float k = (float)((renderTime - a.T) / (b.T - a.T));
                    aim = Mathf.LerpAngle(a.Aim, b.Aim, k);
                    return Vector2.Lerp(a.Pos, b.Pos, k);
                }
            }
            return _snaps[0].Pos;
        }

        void Update()
        {
            if (IsDying) return;
            var net = NetworkManager.Instance;
            if (net == null) return;
            double renderTime = net.EstServerNow - ServerClock.InterpDelayMs;
            var p = Sample(renderTime, out float aim);
            _lastRenderTime = renderTime;
            _hasRenderTime = true;
            if (_err.sqrMagnitude > 1e-6f)
            {
                _err *= Mathf.Exp(-Time.deltaTime / ErrorDecaySec);
                p += _err;
            }
            else _err = Vector2.zero;
            SetPosition(p.x, p.y, SampleY(renderTime));
            SetAim(aim);
            Sliding = !IsDowned && GameSession.MilitiaMult(MilitiaStart) <= 1f && LooksSliding(renderTime, aim);

            // 오래된 스냅샷 정리 (렌더 시각보다 1초 이상 이전, 보간용으로 최소 2개 유지)
            while (_snaps.Count > 2 && _snaps[1].T < renderTime - 1000) _snaps.RemoveAt(0);
        }
    }
}
