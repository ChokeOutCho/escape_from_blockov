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
            p.Place();
            return p;
        }

        const float TracerLength = 1.6f;
        Renderer _renderer;
        float _width = 0.12f;
        float _y = 1.3f;
        Vector2 _origin;
        void Place()
        {
            float len = Mathf.Clamp(_traveled + 0.3f, 0.3f, TracerLength);
            var tail = _pos - _dir * len;
            var mid = (_pos + tail) * 0.5f;
            transform.position = new Vector3(mid.x, _y, mid.y);
            transform.rotation = Quaternion.LookRotation(new Vector3(_dir.x, 0, _dir.y), Vector3.up);
            transform.localScale = new Vector3(_width, _width * 0.8f, len);
            if (_renderer != null && !IsLocal) _renderer.enabled = FogOfWar.Visible(_pos);     // 시야 밖 탄은 숨김
        }

        void Update()
        {
            float step = _speed * Time.deltaTime;
            if (_traveled + step > _range) step = _range - _traveled;
            Vector2 from = _pos;
            Vector2 to = _pos + _dir * step;

            // 벽·멀쩡한 파괴 가능 엄폐물에 막히는 지점까지만 진행 (낮은 엄폐물·반 블럭은 통과)
            float wallT = ObstacleMap.RaycastBullet(from, to, out int cover);
            bool hitWall = wallT <= 1f;
            if (hitWall) to = from + (to - from) * wallT;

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
                    if ((c - closest).sqrMagnitude <= hitDist * hitDist)
                    {
                        _hit.Add(target.PlayerId);
                        GameController.Instance.OnLocalHit(this, target, closest);
                        if (--_hitsLeft <= 0)
                        {
                            Destroy(gameObject);
                            return;
                        }
                    }
                }
            }

            _pos = to;
            _traveled += hitWall ? step * wallT : step;
            Place();
            if (hitWall && cover >= 0 && IsLocal && GameController.Instance != null)
                GameController.Instance.OnLocalCoverHit(this, cover, to);
            if (hitWall && (IsLocal || FogOfWar.Visible(to))) ImpactSpark.Spawn(new Vector3(to.x, 1.3f, to.y), -_dir);   // v10 벽 피격 이펙트
            if (hitWall || _traveled >= _range - 1e-3f) Destroy(gameObject);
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
