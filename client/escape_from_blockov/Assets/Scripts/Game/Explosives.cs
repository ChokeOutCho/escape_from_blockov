using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v13 곡사·폭발 연출 (game-spec 25장). 판정은 모두 서버(SC_EXPLOSION·SC_DAMAGE·SC_KNOCKBACK)가 한다.
    ///  - SpawnLob: 유탄·수류탄이 포물선으로 날아가 착탄 (수류탄은 착탄 뒤 지연 동안 깜빡임)
    ///  - SpawnExplosion: 폭발 구·바닥 고리·먼지
    ///  - LobPreview: 들고 있는 동안 포물선 예고선(점 16개)과 착탄 원(폭발 반경)
    /// 런타임 프리미티브는 RuntimeMaterials.Apply(URP Lit)를 쓴다 (기본 머티리얼은 WebGL에서 분홍).
    /// </summary>
    public static class Explosives
    {
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");

        internal static GameObject Prim(PrimitiveType type, string name, Color c, float emission = 0f)
        {
            var go = GameObject.CreatePrimitive(type);
            Object.Destroy(go.GetComponent<Collider>());
            RuntimeMaterials.Apply(go);
            go.name = name;
            var r = go.GetComponent<Renderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            SetColor(r, c, emission);
            return go;
        }

        internal static void SetColor(Renderer r, Color c, float emission = 0f)
        {
            var mpb = new MaterialPropertyBlock();
            mpb.SetColor(BaseColorId, c);
            mpb.SetColor(ColorId, c);
            if (emission > 0f) mpb.SetColor(EmissionId, c * emission);
            r.SetPropertyBlock(mpb);
        }

        /// <summary>포물선 높이: 거리의 35% (최소 2m)</summary>
        public static float ArcHeight(float dist) => Mathf.Max(2f, dist * 0.35f);

        /// <summary>곡선 위 점: k(0~1)에서 from→to 직선 + 위로 4h·k(1−k)</summary>
        public static Vector3 ArcPoint(Vector3 from, Vector3 to, float k)
        {
            float h = ArcHeight(Vector2.Distance(new Vector2(from.x, from.z), new Vector2(to.x, to.z)));
            return Vector3.Lerp(from, to, k) + Vector3.up * (4f * h * k * (1f - k));
        }

        public static void SpawnLob(Vector3 from, Vector3 to, float flightSec, float fuseSec, bool grenade)
        {
            var go = Prim(PrimitiveType.Sphere, grenade ? "Grenade" : "LauncherShell",
                          grenade ? new Color(0.25f, 0.4f, 0.2f) : new Color(0.9f, 0.55f, 0.15f), grenade ? 0f : 1.5f);
            go.transform.localScale = Vector3.one * (grenade ? 0.35f : 0.3f);
            go.transform.position = from;
            var f = go.AddComponent<LobFlight>();
            f.From = from; f.To = to; f.Flight = Mathf.Max(0.05f, flightSec); f.Fuse = Mathf.Max(0f, fuseSec); f.Born = Time.time;
        }

        public static void SpawnExplosion(Vector3 pos, float radius)
        {
            var go = Prim(PrimitiveType.Sphere, "Explosion", new Color(1f, 0.62f, 0.2f), 3f);
            go.transform.position = pos;
            go.transform.localScale = Vector3.one * 0.3f;
            var e = go.AddComponent<ExplosionFx>();
            e.Radius = Mathf.Max(0.5f, radius);
            e.Born = Time.time;
            var ring = Prim(PrimitiveType.Cylinder, "ExplosionRing", new Color(0.35f, 0.3f, 0.25f));
            ring.transform.position = new Vector3(pos.x, Mathf.Max(0.02f, pos.y - 0.28f), pos.z);
            ring.transform.localScale = new Vector3(radius * 2f, 0.01f, radius * 2f);
            ring.transform.SetParent(go.transform, true);
            DustPuff.Burst(new Vector3(pos.x, Mathf.Max(0f, pos.y - 0.3f), pos.z), 8, radius * 0.5f, 1.6f);
        }
    }

    /// <summary>날아가는 유탄·수류탄 (연출)</summary>
    public sealed class LobFlight : MonoBehaviour
    {
        public Vector3 From, To;
        public float Flight, Fuse, Born;

        void Update()
        {
            float t = Time.time - Born;
            if (t < Flight)
            {
                transform.position = Explosives.ArcPoint(From, To, t / Flight);
                return;
            }
            if (t >= Flight + Fuse + 0.05f) { Destroy(gameObject); return; }
            // 착탄 뒤 지연 (수류탄): 바닥에서 깜빡임
            transform.position = To + Vector3.up * 0.18f;
            bool on = Mathf.Repeat((t - Flight) * (2f + 6f * (t - Flight) / Mathf.Max(0.1f, Fuse)), 1f) < 0.5f;
            Explosives.SetColor(GetComponent<Renderer>(), on ? new Color(1f, 0.25f, 0.2f) : new Color(0.25f, 0.4f, 0.2f), on ? 2f : 0f);
        }
    }

    /// <summary>폭발 구: 0.25초 동안 반경까지 커졌다가 작아지며 사라진다</summary>
    public sealed class ExplosionFx : MonoBehaviour
    {
        public float Radius, Born;
        const float Life = 0.55f;

        void Update()
        {
            float t = (Time.time - Born) / Life;
            if (t >= 1f) { Destroy(gameObject); return; }
            float s = t < 0.4f ? Mathf.Lerp(0.3f, Radius * 1.6f, t / 0.4f) : Mathf.Lerp(Radius * 1.6f, 0.05f, (t - 0.4f) / 0.6f);
            transform.localScale = Vector3.one * s;
        }
    }

    /// <summary>곡사·투척 예고선 (로컬 플레이어 전용): 점 16개 + 착탄 원</summary>
    public sealed class LobPreview : MonoBehaviour
    {
        const int Dots = 16;
        Transform[] _dots;
        Transform _ring;

        public static LobPreview Create()
        {
            var go = new GameObject("LobPreview");
            var p = go.AddComponent<LobPreview>();
            p._dots = new Transform[Dots];
            for (int i = 0; i < Dots; i++)
            {
                var d = Explosives.Prim(PrimitiveType.Sphere, "Dot", new Color(1f, 0.9f, 0.5f), 1.2f);
                d.transform.SetParent(go.transform, false);
                d.transform.localScale = Vector3.one * 0.16f;
                p._dots[i] = d.transform;
            }
            var ring = Explosives.Prim(PrimitiveType.Cylinder, "Ring", new Color(1f, 0.45f, 0.25f), 1.2f);
            ring.transform.SetParent(go.transform, false);
            p._ring = ring.transform;
            go.SetActive(false);
            return p;
        }

        public void Show(Vector3 from, Vector3 to, float radius)
        {
            if (!gameObject.activeSelf) gameObject.SetActive(true);
            for (int i = 0; i < Dots; i++)
                _dots[i].position = Explosives.ArcPoint(from, to, (i + 1f) / (Dots + 1f));
            _ring.position = to + Vector3.up * 0.03f;
            _ring.localScale = new Vector3(radius * 2f, 0.01f, radius * 2f);
        }

        public void Hide()
        {
            if (gameObject.activeSelf) gameObject.SetActive(false);
        }
    }
}
