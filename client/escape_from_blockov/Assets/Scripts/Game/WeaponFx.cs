using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 무기 발사 연출 (2026-12-11, 케로로팡팡 영상):
    ///  - MuzzleStar: 기관총 총구의 큰 네 갈래 별 모양 불꽃 (카메라를 바라봄, 무작위 회전, 0.05초)
    ///  - ShellCasing: 오른쪽 위로 튀는 금색 탄피 (중력·한 번 튀김, 0.9초)
    ///  - SniperTrail: 저격총 탄 궤적 — 분홍 빛줄기(흰 심)가 쏜 자리부터 맞은 자리까지 남아 0.8초 동안 가늘어지며 사라짐 + 끝점 번쩍임
    /// 반투명은 Explosives.FxMaterial(M_FxTransparent), 불투명 발광은 Explosives.Prim(URP Lit)
    /// </summary>
    public sealed class MuzzleStar : MonoBehaviour
    {
        float _born, _size;
        Transform[] _rays;
        const float Life = 0.06f;

        public static void Spawn(Vector3 pos, float size)
        {
            var go = new GameObject("MuzzleStar");
            go.transform.position = pos;
            var s = go.AddComponent<MuzzleStar>();
            s._born = Time.time;
            s._size = size;
            s._rays = new Transform[4];
            for (int i = 0; i < 4; i++)
            {
                bool main = i < 2;      // 긴 십자 2개 + 짧은 대각 2개
                var c = main ? new Color(1f, 0.95f, 0.7f, 0.95f) : new Color(1f, 0.75f, 0.25f, 0.85f);
                var ray = Explosives.FxPrim(PrimitiveType.Cube, "Ray", c);
                ray.transform.SetParent(go.transform, false);
                ray.transform.localRotation = Quaternion.Euler(0, 0, i * 90f + (main ? 0f : 45f));
                ray.transform.localScale = main ? new Vector3(size, size * 0.09f, 0.01f) : new Vector3(size * 0.55f, size * 0.07f, 0.01f);
                s._rays[i] = ray.transform;
            }
            var core = Explosives.FxPrim(PrimitiveType.Sphere, "Core", new Color(1f, 1f, 0.9f, 0.95f));
            core.transform.SetParent(go.transform, false);
            core.transform.localScale = Vector3.one * size * 0.22f;
            s.Face();
        }

        void Face()
        {
            var cam = Camera.main;
            if (cam == null) return;
            transform.rotation = Quaternion.LookRotation(transform.position - cam.transform.position) * Quaternion.Euler(0, 0, Random.Range(0f, 90f));
        }

        void Update()
        {
            float t = (Time.time - _born) / Life;
            if (t >= 1f) { Destroy(gameObject); return; }
            transform.localScale = Vector3.one * Mathf.Lerp(1f, 1.25f, t);
        }
    }

    public sealed class ShellCasing : MonoBehaviour
    {
        Vector3 _vel, _spin;
        float _born;
        bool _bounced;
        const float Life = 0.9f, Gravity = 14f;

        /// <summary>pos = 총 옆, right = 탄피가 튀는 쪽(사수 오른쪽)</summary>
        public static void Spawn(Vector3 pos, Vector3 right)
        {
            var go = Explosives.Prim(PrimitiveType.Cylinder, "ShellCasing", new Color(0.95f, 0.75f, 0.25f), 0.6f);
            go.transform.position = pos;
            go.transform.localScale = new Vector3(0.05f, 0.06f, 0.05f);
            var s = go.AddComponent<ShellCasing>();
            s._born = Time.time;
            s._vel = right * Random.Range(2.0f, 3.2f) + Vector3.up * Random.Range(2.2f, 3.4f) + Random.insideUnitSphere * 0.5f;
            s._spin = Random.insideUnitSphere * 900f;
        }

        void Update()
        {
            float age = Time.time - _born;
            if (age >= Life) { Destroy(gameObject); return; }
            float dt = Time.deltaTime;
            _vel.y -= Gravity * dt;
            var p = transform.position + _vel * dt;
            float floor = ObstacleMap.FootFloor(p.x, p.z, 0.05f) + 0.02f;
            if (p.y < floor)
            {
                p.y = floor;
                if (!_bounced) { _bounced = true; _vel = new Vector3(_vel.x * 0.4f, -_vel.y * 0.35f, _vel.z * 0.4f); }
                else _vel = Vector3.zero;
            }
            transform.position = p;
            if (_vel.sqrMagnitude > 0.01f) transform.Rotate(_spin * dt, Space.Self);
            if (age > Life - 0.2f) transform.localScale = new Vector3(0.05f, 0.06f, 0.05f) * ((Life - age) / 0.2f);
        }
    }

    public sealed class SniperTrail : MonoBehaviour
    {
        Renderer _glow, _core;
        Transform _glowT, _coreT;
        MaterialPropertyBlock _mpb;
        float _born, _len;
        const float Life = 0.8f, GlowWidth = 0.22f, CoreWidth = 0.07f;
        static readonly Color GlowColor = new Color(1f, 0.35f, 0.85f, 0.75f), CoreColor = new Color(1f, 0.92f, 1f, 0.95f);

        public static void Spawn(Vector3 from, Vector3 to)
        {
            var d = to - from;
            float len = d.magnitude;
            if (len < 0.3f) return;
            var go = new GameObject("SniperTrail");
            go.transform.position = (from + to) * 0.5f;
            go.transform.rotation = Quaternion.LookRotation(d / len);
            var s = go.AddComponent<SniperTrail>();
            s._len = len;
            s._born = Time.time;
            s._mpb = new MaterialPropertyBlock();
            var glow = Explosives.FxPrim(PrimitiveType.Cylinder, "Glow", GlowColor);
            glow.transform.SetParent(go.transform, false);
            glow.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);     // 실린더 축(Y) → 진행 방향(Z)
            var core = Explosives.FxPrim(PrimitiveType.Cylinder, "Core", CoreColor);
            core.transform.SetParent(go.transform, false);
            core.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            s._glow = glow.GetComponent<Renderer>(); s._glowT = glow.transform;
            s._core = core.GetComponent<Renderer>(); s._coreT = core.transform;
            s.Apply(0f);
            // 끝점 번쩍임
            var flash = Explosives.Prim(PrimitiveType.Sphere, "SniperHitFlash", new Color(1f, 0.9f, 0.4f), 3f);
            flash.transform.position = to;
            flash.transform.localScale = Vector3.one * 0.6f;
            flash.AddComponent<ExplosionFx>().Radius = 0.45f;
            flash.GetComponent<ExplosionFx>().Born = Time.time;
        }

        void Apply(float t)
        {
            float k = 1f - t;
            float gw = GlowWidth * Mathf.Lerp(0.25f, 1f, k), cw = CoreWidth * k * k;
            _glowT.localScale = new Vector3(gw, _len * 0.5f, gw);       // 실린더 높이 2 → 반
            _coreT.localScale = new Vector3(cw, _len * 0.5f, cw);
            var g = GlowColor; g.a *= k;
            var c = CoreColor; c.a *= k * k;
            _mpb.SetColor("_BaseColor", g); _mpb.SetColor("_Color", g); _glow.SetPropertyBlock(_mpb);
            _mpb.SetColor("_BaseColor", c); _mpb.SetColor("_Color", c); _core.SetPropertyBlock(_mpb);
        }

        void Update()
        {
            float t = (Time.time - _born) / Life;
            if (t >= 1f) { Destroy(gameObject); return; }
            Apply(t);
        }
    }
}
