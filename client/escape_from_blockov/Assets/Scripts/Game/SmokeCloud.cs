using System.Collections.Generic;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v16 연막 (game-spec 29.5). 서버 SC_SMOKE(또는 연습장)로 만든다. 피해·판정 없음 — 시야만 가린다.
    ///  - 회색 반투명 덩어리 여러 개가 1초 동안 퍼지고, 끝나기 2초 전부터 옅어진다
    ///  - Blocks(a, b): 시선이 연기를 지나는지 (이름표·조준선 빨강·적 체력 표시를 숨기는 데 쓴다)
    /// </summary>
    public sealed class SmokeCloud : MonoBehaviour
    {
        public static readonly List<SmokeCloud> Active = new List<SmokeCloud>();
        internal static void ResetStatics() => Active.Clear();

        public Vector2 Center;
        public float Radius;
        float _born, _life;
        readonly List<Renderer> _puffs = new List<Renderer>();
        readonly List<Vector3> _offsets = new List<Vector3>();
        readonly List<float> _sizes = new List<float>();
        MaterialPropertyBlock _mpb;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");
        const float FadeIn = 1f, FadeOut = 2f;

        /// <summary>lifeLeft = 남은 초, age = 이미 지난 초 (늦게 받은 경우 퍼지는 연출을 건너뛴다)</summary>
        public static SmokeCloud Spawn(Vector3 groundPos, float radius, float lifeLeft, float age = 0f)
        {
            radius = Mathf.Max(1f, radius);
            var root = new GameObject("Smoke");
            root.transform.position = groundPos;
            var s = root.AddComponent<SmokeCloud>();
            s.Center = new Vector2(groundPos.x, groundPos.z);
            s.Radius = radius;
            s._born = Time.time - Mathf.Max(0f, age);
            s._life = Mathf.Max(0.5f, lifeLeft) + Mathf.Max(0f, age);
            s._mpb = new MaterialPropertyBlock();
            int n = Mathf.Clamp(Mathf.RoundToInt(radius * 3f), 10, 24);
            for (int i = 0; i < n; i++)
            {
                float a = (i + Random.value * 0.7f) * Mathf.PI * 2f / n * 2.3f;
                float d = Mathf.Sqrt(Random.value) * radius * 0.75f;
                float h = Random.Range(0.6f, 2.6f);
                var go = Explosives.FxPrim(PrimitiveType.Sphere, "SmokePuff", new Color(0.78f, 0.78f, 0.8f, 0f));
                go.transform.SetParent(root.transform, false);
                var off = new Vector3(Mathf.Cos(a) * d, h, Mathf.Sin(a) * d);
                go.transform.localPosition = off;
                s._puffs.Add(go.GetComponent<Renderer>());
                s._offsets.Add(off);
                s._sizes.Add(Random.Range(0.55f, 0.85f) * radius * 1.1f);
            }
            Active.Add(s);
            return s;
        }

        void OnDestroy() => Active.Remove(this);

        void Update()
        {
            float age = Time.time - _born;
            if (age >= _life) { Destroy(gameObject); return; }
            float grow = Mathf.SmoothStep(0.25f, 1f, Mathf.Clamp01(age / FadeIn));
            float alpha = 0.92f * Mathf.Clamp01(age / (FadeIn * 0.6f)) * Mathf.Clamp01((_life - age) / FadeOut);
            for (int i = 0; i < _puffs.Count; i++)
            {
                var t = _puffs[i].transform;
                float wob = Mathf.Sin(age * 0.6f + i * 1.7f) * 0.15f;
                t.localScale = Vector3.one * (_sizes[i] * grow * (1f + wob * 0.3f));
                t.localPosition = _offsets[i] * grow + new Vector3(wob, age * 0.03f, -wob);
                float shade = 0.72f + 0.1f * Mathf.Sin(i * 2.3f);
                var c = new Color(shade, shade, shade + 0.02f, alpha);
                _mpb.SetColor(BaseColorId, c);
                _mpb.SetColor(ColorId, c);
                _puffs[i].SetPropertyBlock(_mpb);
            }
        }

        /// <summary>충분히 짙어졌는가 (퍼지기 시작 0.5초 뒤 ~ 끝나기 1초 전)</summary>
        public bool Dense { get { float age = Time.time - _born; return age > 0.5f && _life - age > 1f; } }

        /// <summary>평면 시선 a → b가 짙은 연기 원을 지나면 true (끝점이 연기 안이어도 true)</summary>
        public static bool Blocks(Vector2 a, Vector2 b)
        {
            for (int i = 0; i < Active.Count; i++)
            {
                var s = Active[i];
                if (s == null || !s.Dense) continue;
                Vector2 d = b - a;
                float len2 = d.sqrMagnitude;
                float t = len2 > 1e-6f ? Mathf.Clamp01(Vector2.Dot(s.Center - a, d) / len2) : 0f;
                if ((a + d * t - s.Center).sqrMagnitude < s.Radius * s.Radius * 0.81f) return true;
            }
            return false;
        }
    }
}
