using System.Collections.Generic;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 투사체 (game-spec 7.2).
    ///  - 로컬 탄(내가 쏜 탄): 매 프레임 이동 + 원격 캐릭터(화면에 그려진 위치)와 원-선분 충돌 → HitReporter에 보고, 히트 마커(예측)
    ///    멀쩡한 파괴 가능 엄폐물에 닿으면 멈추고 엄폐물 피격으로 보고 (game-spec 3.6)
    ///  - 관찰자 탄(SC_FIRE): 이동·연출만. 사거리 도달·벽/엄폐물 충돌 또는 해당 ShotSeq의 SC_DAMAGE 수신 시 제거
    /// </summary>
    public sealed class Projectile : MonoBehaviour
    {
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");

        public uint ShooterId { get; private set; }
        public uint ShotSeq { get; private set; }
        public byte Pellet { get; private set; }
        public bool IsLocal { get; private set; }

        Vector2 _pos, _dir;
        float _speed, _range, _radius, _traveled;
        int _hitsLeft;
        readonly HashSet<uint> _hit = new HashSet<uint>();
        WeaponDef _w;
        /// <summary>연습장(오프라인)에서 내가 쏜 탄: 과녁 판정·폭발을 클라가 직접 한다</summary>
        bool PracticeLocal => IsLocal && GameSession.Practice && PracticeRange.Instance != null;

        public static Projectile Spawn(uint shooterId, uint shotSeq, byte pellet, bool isLocal,
                                       Vector2 origin, Vector2 dir, WeaponDef w, float shooterY = 0f)
        {
            // v10 (20.10): 구체 대신 짧고 약간 두꺼운 궤적 (진행 방향으로 늘린 상자, 꼬리가 탄 위치를 따라온다)
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(go.GetComponent<Collider>());
            RuntimeMaterials.Apply(go);
            go.name = $"Projectile_{shooterId}_{shotSeq}_{pellet}";
            go.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            var p = go.AddComponent<Projectile>();
            p.ShooterId = shooterId;
            p.ShotSeq = shotSeq;
            p.Pellet = pellet;
            p.IsLocal = isLocal;
            p._pos = origin;
            p._dir = dir.normalized;
            p._speed = w.ProjectileSpeed;
            p._range = w.Range;
            p._radius = w.ProjectileRadius;
            p._hitsLeft = 1 + w.Pierce;
            p._w = w;

            var mpb = new MaterialPropertyBlock();
            var c = isLocal ? new Color(1f, 0.92f, 0.45f) : new Color(1f, 0.7f, 0.35f);
            mpb.SetColor(BaseColorId, c);
            mpb.SetColor(ColorId, c);
            mpb.SetColor("_EmissionColor", c * 2f);
            p._renderer = go.GetComponent<Renderer>();
            p._renderer.SetPropertyBlock(mpb);
            p._width = Mathf.Clamp(w.ProjectileRadius * 0.6f, 0.1f, 0.18f);
            p._origin = origin;
            p._y = 1.3f + shooterY;      // v13: 쏜 사람 발 높이 (낮은 구조물 위, 연출만 — 판정은 2D)
            p._trailStart = new Vector3(origin.x, p._y, origin.y);
            p._groundStop = ObstacleMap.BulletGroundStop(origin, p._dir, p._y, 0f, p._range);
            p.Place();
            return p;
        }

        /// <summary>내 탄 연출 (2026-12-10): 총구에서 시작해 조준 지점 높이로 기울어 날아간다. 판정(_pos, 2D)은 그대로</summary>
        public void SetVisualStart(Vector3 muzzle, float slope)
        {
            _slope = slope;
            _muzzleOff = new Vector2(muzzle.x - _origin.x, muzzle.z - _origin.y);
            _y = muzzle.y;
            _trailStart = muzzle;
            _groundStop = ObstacleMap.BulletGroundStop(_origin, _dir, _y, _slope, _range);
            Place();
        }
        float _slope;
        float _groundStop = float.MaxValue;     // v15: 바닥·낮은 엄폐물에서 멈추는 수평 거리 (game-spec 27.3)

        /// <summary>관찰자 탄 (SC_FIRE.Slope): 같은 기울기로 날고 같은 곳에서 멈춘다</summary>
        public void SetSlope(float slope)
        {
            _slope = slope;
            _groundStop = ObstacleMap.BulletGroundStop(_origin, _dir, _y, _slope, _range);
            Place();
        }
        Vector3 _trailStart;
        bool _finished;
        /// <summary>저격총(조준경 무기): 끝날 때 쏜 자리부터 끝점까지 궤적을 남긴다 (SniperTrail)</summary>
        bool TrailWeapon => _w != null && CameraRig.IsScopeWeapon(_w) && Pellet == 0;

        /// <summary>탄을 끝낸다 (맞음·벽·사거리 끝·서버 피해 수신). at = 끝난 2D 지점 (없으면 지금 위치)</summary>
        public void Finish(Vector2? at)
        {
            if (_finished) return;
            _finished = true;
            if (TrailWeapon)
            {
                var p = at ?? _pos;
                var off = _muzzleOff * Mathf.Clamp01(1f - _traveled / 3f);
                float dist = Vector2.Distance(_origin, p);
                SniperTrail.Spawn(_trailStart, new Vector3(p.x + off.x, Mathf.Max(0.3f, _y + _slope * dist), p.y + off.y));
            }
            Destroy(gameObject);
        }
        float CurrentY => Mathf.Max(0.3f, _y + _slope * _traveled);
        Vector2 _muzzleOff;     // 총구가 판정 원점에서 떨어진 만큼 (처음 3m 동안 0으로 줄인다)

        const float TracerLength = 1.6f;
        Renderer _renderer;
        float _width = 0.12f;
        float _y = 1.3f;
        Vector2 _origin;
        void Place()
        {
            float len = Mathf.Clamp(_traveled + 0.3f, 0.3f, TracerLength);
            var off = _muzzleOff * Mathf.Clamp01(1f - _traveled / 3f);
            var head = _pos + off;
            var tail = head - _dir * len;
            var mid = (head + tail) * 0.5f;
            float yMid = Mathf.Max(0.05f, _y + _slope * Mathf.Max(0f, _traveled - len * 0.5f));
            transform.position = new Vector3(mid.x, yMid, mid.y);
            transform.rotation = Quaternion.LookRotation(new Vector3(_dir.x, _slope, _dir.y), Vector3.up);
            transform.localScale = new Vector3(_width, _width * 0.8f, len);
            if (_renderer != null && !IsLocal) _renderer.enabled = FogOfWar.Visible(_pos);     // 시야 밖 탄은 숨김
        }

        void Update()
        {
            float step = _speed * Time.deltaTime;
            if (_traveled + step > _range) step = _range - _traveled;
            bool hitGround = false;
            if (_traveled + step >= _groundStop) { step = Mathf.Max(0f, _groundStop - _traveled); hitGround = true; }     // v15: 바닥·낮은 엄폐물
            Vector2 from = _pos;
            Vector2 to = _pos + _dir * step;

            // 벽·멀쩡한 파괴 가능 엄폐물에 막히는 지점까지만 진행 (낮은 엄폐물·반 블럭은 통과)
            float wallT = ObstacleMap.RaycastBullet(from, to, out int cover);
            bool hitWall = wallT <= 1f;
            if (hitWall) { to = from + (to - from) * wallT; hitGround = false; }

            if (IsLocal && GameController.Instance != null)
            {
                float hitDist = GameSession.CharacterRadius + _radius;
                foreach (var target in GameController.Instance.RemoteCharacters)
                {
                    if (target == null || target.IsDying || _hit.Contains(target.PlayerId)) continue;
                    if (target.Team == GameSession.MyTeam) continue;     // 아군 사격 없음: 탄이 아군을 통과 (18.10)
                    Vector2 c = target.PosXZ;
                    Vector2 seg = to - from;
                    float len2 = seg.sqrMagnitude;
                    float t = len2 > 1e-6f ? Mathf.Clamp01(Vector2.Dot(c - from, seg) / len2) : 0f;
                    Vector2 closest = from + seg * t;
                    // v15 (27.4): 탄 높이가 대상 몸통 [발 - 0.3, 발 + 2.3] 안 (서버와 같은 규칙)
                    float hy = _y + _slope * (_traveled + Vector2.Distance(from, closest));
                    float fy = target.transform.position.y;
                    if (hy < fy - ObstacleMap.BodyBelow || hy > fy + ObstacleMap.BodyAbove) continue;
                    if ((c - closest).sqrMagnitude <= hitDist * hitDist)
                    {
                        _hit.Add(target.PlayerId);
                        GameController.Instance.OnLocalHit(this, target, closest);
                        if (--_hitsLeft <= 0)
                        {
                            Finish(closest);
                            return;
                        }
                    }
                }
            }

            if (PracticeLocal)
            {
                var range = PracticeRange.Instance;
                float hitDist = GameSession.CharacterRadius + _radius;
                foreach (var target in range.Targets)
                {
                    if (_hit.Contains(target.Id)) continue;
                    Vector2 c = target.Pos;
                    Vector2 seg = to - from;
                    float len2 = seg.sqrMagnitude;
                    float t = len2 > 1e-6f ? Mathf.Clamp01(Vector2.Dot(c - from, seg) / len2) : 0f;
                    Vector2 closest = from + seg * t;
                    if ((c - closest).sqrMagnitude > hitDist * hitDist) continue;
                    // 높이: 탄(연출 높이)이 과녁 몸(발 ~ 발 + 2m)을 지나야 맞는다 — 높은 곳 과녁은 위를 겨눠야 한다
                    float by = _y + _slope * (_traveled + Vector2.Distance(from, closest));
                    if (by < target.BaseY - ObstacleMap.BodyBelow || by > target.BaseY + ObstacleMap.BodyAbove) continue;
                    _hit.Add(target.Id);
                    if (_w.Explosive)
                    {
                        // 유탄 직사: 맞은 자리에서 폭발 (직접 피해 없음, 서버와 같음)
                        range.Explode(new Vector3(closest.x, CurrentY, closest.y), _w);
                        Finish(closest);
                        return;
                    }
                    range.Hit(target, _w.Damage, closest, _w);
                    if (--_hitsLeft <= 0) { Finish(closest); return; }
                }
            }

            _pos = to;
            _traveled += hitWall ? step * wallT : step;
            Place();
            if (hitWall && cover >= 0 && IsLocal && GameController.Instance != null)
                GameController.Instance.OnLocalCoverHit(this, cover, to);
            if (hitWall && (IsLocal || FogOfWar.Visible(to))) ImpactSpark.Spawn(new Vector3(to.x, IsLocal ? CurrentY : 1.3f, to.y), -_dir);   // v10 벽 피격 이펙트
            if (hitGround && (IsLocal || FogOfWar.Visible(to))) { ImpactSpark.Spawn(new Vector3(to.x, CurrentY, to.y), -_dir); DustPuff.Spawn(new Vector3(to.x, CurrentY, to.y), 0.4f); }     // v15 바닥·낮은 엄폐물
            if (hitWall || hitGround || _traveled >= _range - 1e-3f)
            {
                if (PracticeLocal && _w.Explosive)
                {
                    var at = hitWall ? to - _dir * 0.15f : to;      // 벽 칸 안에서 터지면 모든 과녁이 벽에 막힌 것으로 계산되므로 살짝 앞
                    PracticeRange.Instance.Explode(new Vector3(at.x, CurrentY, at.y), _w);    // 벽·사거리 끝에서 폭발
                }
                Finish(null);
            }
        }
    }

    /// <summary>v10 탄이 벽·엄폐물에 막힐 때 튀는 불꽃 (작은 상자 6개, 0.3초)</summary>
    public sealed class ImpactSpark : MonoBehaviour
    {
        Vector3 _vel;
        float _born;
        static int s_frame, s_count;

        public static void Spawn(Vector3 pos, Vector2 back)
        {
            if (s_frame != Time.frameCount) { s_frame = Time.frameCount; s_count = 0; }
            if (++s_count > 6) return;      // 산탄이 한꺼번에 막혀도 프레임당 6번까지
            var mpb = new MaterialPropertyBlock();
            var c = new Color(1f, 0.8f, 0.4f);
            mpb.SetColor("_BaseColor", c); mpb.SetColor("_Color", c); mpb.SetColor("_EmissionColor", c * 2.5f);
            for (int i = 0; i < 6; i++)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Destroy(go.GetComponent<Collider>());
                RuntimeMaterials.Apply(go);
                var r = go.GetComponent<Renderer>();
                r.SetPropertyBlock(mpb);
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                go.transform.position = pos;
                go.transform.localScale = Vector3.one * Random.Range(0.06f, 0.11f);
                var s = go.AddComponent<ImpactSpark>();
                var spread = Random.insideUnitCircle * 0.9f;
                var d = (back + spread).normalized;
                s._vel = new Vector3(d.x, Random.Range(0.3f, 1.2f), d.y) * Random.Range(3f, 7f);
                s._born = Time.time;
            }
        }

        void Update()
        {
            float age = Time.time - _born;
            if (age > 0.3f) { Destroy(gameObject); return; }
            _vel += Vector3.down * 18f * Time.deltaTime;
            transform.position += _vel * Time.deltaTime;
            transform.localScale *= 1f - 2.5f * Time.deltaTime;
        }
    }
}
