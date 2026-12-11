using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v13 곡사·폭발 연출 (game-spec 25장). 판정은 모두 서버(SC_EXPLOSION·SC_DAMAGE·SC_KNOCKBACK)가 한다.
    ///  - SpawnLob: 유탄·수류탄이 포물선으로 날아가 착탄 (수류탄은 착탄 뒤 지연 동안 깜빡임 + 바닥 위험 원)
    ///  - SpawnExplosion: 팡팡식 폭발 — 번쩍임, 만화풍 연기 덩어리(수류탄 보라·유탄 노랑)가 커졌다가 위로 흩어지며 약 1초,
    ///    바닥 충격 고리, 전기 불꽃, 먼지
    ///  - LobPreview: 들고 있는 동안 포물선 점선(하늘색)과 착탄 원반(폭발 반경, 반투명 + 테두리)
    /// 런타임 프리미티브는 RuntimeMaterials.Apply(URP Lit)를, 반투명은 Resources/Materials/M_FxTransparent를 쓴다.
    /// </summary>
    public static class Explosives
    {
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        static Material _fxMat;
        static Mesh _ringMesh, _discMesh;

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

        /// <summary>반투명 연출용 머티리얼 (URP Unlit Transparent). 없으면 공용 Lit(불투명)</summary>
        internal static Material FxMaterial
        {
            get
            {
                if (_fxMat == null)
                {
                    _fxMat = Resources.Load<Material>("Materials/M_FxTransparent");
                    if (_fxMat == null) _fxMat = RuntimeMaterials.Lit;
                }
                return _fxMat;
            }
        }

        /// <summary>반투명 프리미티브 (색의 알파 = 불투명도)</summary>
        internal static GameObject FxPrim(PrimitiveType type, string name, Color c)
        {
            var go = GameObject.CreatePrimitive(type);
            Object.Destroy(go.GetComponent<Collider>());
            go.name = name;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = FxMaterial;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            SetColor(r, c);
            return go;
        }

        /// <summary>바닥에 눕힌 반투명 메시 (ring = 반지름 1의 고리 0.86~1, 아니면 원반)</summary>
        internal static GameObject FxFlat(string name, bool ring, Color c)
        {
            var go = new GameObject(name);
            go.AddComponent<MeshFilter>().sharedMesh = ring ? RingMesh : DiscMesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = FxMaterial;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            SetColor(r, c);
            return go;
        }

        static Mesh RingMesh => _ringMesh != null ? _ringMesh : (_ringMesh = BuildRing(0.86f, 1f, 48));
        static Mesh DiscMesh => _discMesh != null ? _discMesh : (_discMesh = BuildRing(0f, 1f, 48));

        static Mesh BuildRing(float inner, float outer, int seg)
        {
            var v = new Vector3[seg * 2];
            var t = new int[seg * 6];
            for (int i = 0; i < seg; i++)
            {
                float a = i * Mathf.PI * 2f / seg;
                var d = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                v[i * 2] = d * inner;
                v[i * 2 + 1] = d * outer;
                int n = (i + 1) % seg;
                t[i * 6 + 0] = i * 2; t[i * 6 + 1] = n * 2 + 1; t[i * 6 + 2] = i * 2 + 1;
                t[i * 6 + 3] = i * 2; t[i * 6 + 4] = n * 2; t[i * 6 + 5] = n * 2 + 1;
            }
            var m = new Mesh { name = inner > 0f ? "FxRing" : "FxDisc", vertices = v, triangles = t };
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        /// <summary>포물선 높이: 거리의 35% (최소 2m). 착탄 판정(ObstacleMap.LobLanding)과 같은 식 — 벽보다 낮게 지나는 곡사는 그 앞에 떨어진다</summary>
        public static float ArcHeight(float dist) => ObstacleMap.LobArcHeight(dist);

        public static float ArcHeight(Vector3 from, Vector3 to) => ArcHeight(Vector2.Distance(new Vector2(from.x, from.z), new Vector2(to.x, to.z)));

        /// <summary>곡선 위 점: k(0~1)에서 from→to 직선 + 위로 4h·k(1−k)</summary>
        public static Vector3 ArcPoint(Vector3 from, Vector3 to, float k) => ArcPoint(from, to, k, ArcHeight(from, to));

        public static Vector3 ArcPoint(Vector3 from, Vector3 to, float k, float h)
            => Vector3.Lerp(from, to, k) + Vector3.up * (4f * h * k * (1f - k));

        /// <summary>blastRadius &gt; 0이면 수류탄 착탄 지점에 위험 원을 날아가는 동안·지연 동안 보여 준다</summary>
        /// <summary>wallHit: 수류탄이 벽에 맞은 자리 (있으면 거기까지 포물선으로 날아가 맞고 바닥(to)으로 툭 떨어진다)</summary>
        public static void SpawnLob(Vector3 from, Vector3 to, float flightSec, float fuseSec, bool grenade, float blastRadius = 0f, Vector3? wallHit = null)
        {
            var go = Prim(PrimitiveType.Sphere, grenade ? "Grenade" : "LauncherShell",
                          grenade ? new Color(0.25f, 0.4f, 0.2f) : new Color(0.9f, 0.55f, 0.15f), grenade ? 0f : 1.5f);
            go.transform.localScale = Vector3.one * (grenade ? 0.35f : 0.3f);
            go.transform.position = from;
            var f = go.AddComponent<LobFlight>();
            f.From = from; f.To = to; f.Flight = Mathf.Max(0.05f, flightSec); f.Fuse = Mathf.Max(0f, fuseSec); f.Born = Time.time;
            f.Arc = ArcHeight(from, to);
            if (wallHit.HasValue)
            {
                f.HasWallHit = true;
                f.WallHit = wallHit.Value;
                f.Arc = ArcHeight(from, wallHit.Value);
                f.DropTime = Mathf.Min(0.35f, Mathf.Sqrt(2f * Mathf.Max(0f, wallHit.Value.y - to.y) / 20f), f.Flight * 0.6f);
            }
            if (grenade && blastRadius > 0.1f) f.Warning = DangerCircle.Create(to, blastRadius, f.Flight + f.Fuse);
        }

        /// <summary>폭발 연출. grenade = 수류탄(보라 연기), 아니면 유탄(노랑·주황 연기)</summary>
        public static void SpawnExplosion(Vector3 pos, float radius, bool grenade = false)
        {
            radius = Mathf.Max(0.5f, radius);
            float groundY = Mathf.Max(0f, pos.y - 0.3f);
            var flashColor = grenade ? new Color(1f, 0.75f, 0.95f) : new Color(1f, 0.85f, 0.35f);

            // 번쩍임: 0.25초 동안 반경 근처까지 커졌다가 사라진다
            var go = Prim(PrimitiveType.Sphere, "Explosion", flashColor, 3f);
            go.transform.position = pos;
            go.transform.localScale = Vector3.one * 0.3f;
            var e = go.AddComponent<ExplosionFx>();
            e.Radius = radius;
            e.Born = Time.time;

            // 연기 덩어리
            Color hot = grenade ? new Color(1f, 0.45f, 0.95f, 0.95f) : new Color(1f, 0.9f, 0.3f, 0.95f);
            Color cold = grenade ? new Color(0.55f, 0.25f, 0.7f, 0.85f) : new Color(1f, 0.55f, 0.2f, 0.85f);
            int puffs = Mathf.Clamp(Mathf.RoundToInt(6 + radius * 1.5f), 7, 14);
            for (int i = 0; i < puffs; i++)
            {
                float a = (i + Random.value * 0.6f) * Mathf.PI * 2f / puffs;
                float d = Random.Range(0.15f, 0.55f) * radius;
                var start = new Vector3(pos.x + Mathf.Cos(a) * d * 0.4f, groundY + Random.Range(0.4f, 1.2f), pos.z + Mathf.Sin(a) * d * 0.4f);
                var vel = new Vector3(Mathf.Cos(a) * d * 1.2f, Random.Range(0.8f, 1.8f), Mathf.Sin(a) * d * 1.2f);
                SmokePuff.Spawn(start, vel, radius * Random.Range(0.45f, 0.75f), Random.Range(0.85f, 1.15f), hot, cold, i * 0.015f);
            }

            // 바닥 충격 고리
            ShockRing.Spawn(new Vector3(pos.x, groundY + 0.04f, pos.z), radius * 1.15f, new Color(1f, 0.97f, 0.85f, 0.85f));

            // 전기 불꽃
            var sparkColor = new Color(1f, 0.95f, 0.35f);
            for (int i = 0; i < 7; i++)
            {
                float a = Random.value * Mathf.PI * 2f;
                var dir = new Vector3(Mathf.Cos(a), Random.Range(0.1f, 0.6f), Mathf.Sin(a)).normalized;
                Spark.Spawn(new Vector3(pos.x, groundY + 0.3f, pos.z), dir * Random.Range(radius * 2.2f, radius * 3.5f), sparkColor);
            }

            DustPuff.Burst(new Vector3(pos.x, groundY, pos.z), 6, radius * 0.6f, 1.4f);
        }
    }

    /// <summary>날아가는 유탄·수류탄 (연출)</summary>
    public sealed class LobFlight : MonoBehaviour
    {
        public Vector3 From, To;
        public float Flight, Fuse, Born, Arc, DropTime;
        public bool HasWallHit;
        public Vector3 WallHit;
        public DangerCircle Warning;

        void Update()
        {
            float t = Time.time - Born;
            if (t < Flight)
            {
                if (HasWallHit)
                {
                    // 벽까지 포물선 → 맞고 바닥으로 툭 (중력처럼 점점 빠르게)
                    float arcT = Flight - DropTime;
                    if (t < arcT) transform.position = Explosives.ArcPoint(From, WallHit, t / arcT, Arc);
                    else
                    {
                        float k = (t - arcT) / Mathf.Max(0.01f, DropTime);
                        transform.position = Vector3.Lerp(WallHit, To, k * k);
                    }
                    return;
                }
                transform.position = Explosives.ArcPoint(From, To, t / Flight, Arc);
                return;
            }
            if (t >= Flight + Fuse + 0.05f) { Destroy(gameObject); return; }
            // 착탄 뒤 지연 (수류탄): 바닥에서 깜빡임
            transform.position = To + Vector3.up * 0.18f;
            bool on = Mathf.Repeat((t - Flight) * (2f + 6f * (t - Flight) / Mathf.Max(0.1f, Fuse)), 1f) < 0.5f;
            Explosives.SetColor(GetComponent<Renderer>(), on ? new Color(1f, 0.25f, 0.2f) : new Color(0.25f, 0.4f, 0.2f), on ? 2f : 0f);
        }

        void OnDestroy()
        {
            if (Warning != null) Destroy(Warning.gameObject);
        }
    }

    /// <summary>폭발 번쩍임: 0.25초 동안 반경까지 커졌다가 작아지며 사라진다</summary>
    public sealed class ExplosionFx : MonoBehaviour
    {
        public float Radius, Born;
        const float Life = 0.25f;

        void Update()
        {
            float t = (Time.time - Born) / Life;
            if (t >= 1f) { Destroy(gameObject); return; }
            float s = t < 0.35f ? Mathf.Lerp(0.3f, Radius * 1.1f, t / 0.35f) : Mathf.Lerp(Radius * 1.1f, 0.05f, (t - 0.35f) / 0.65f);
            transform.localScale = Vector3.one * s;
        }
    }

    /// <summary>만화풍 연기 덩어리: 0.15초 만에 부풀고, 위·바깥으로 느려지며 떠오르다 사라진다 (색 hot → cold)</summary>
    public sealed class SmokePuff : MonoBehaviour
    {
        Vector3 _vel;
        float _born, _life, _size, _delay;
        Color _hot, _cold;
        Renderer _r;
        MaterialPropertyBlock _mpb;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");

        public static void Spawn(Vector3 pos, Vector3 vel, float size, float life, Color hot, Color cold, float delay)
        {
            var go = Explosives.FxPrim(PrimitiveType.Sphere, "SmokePuff", hot);
            go.transform.position = pos;
            go.transform.localScale = Vector3.zero;
            var p = go.AddComponent<SmokePuff>();
            p._vel = vel; p._born = Time.time; p._life = life; p._size = size; p._delay = delay;
            p._hot = hot; p._cold = cold;
            p._r = go.GetComponent<Renderer>();
            p._mpb = new MaterialPropertyBlock();
        }

        void Update()
        {
            float age = Time.time - _born - _delay;
            if (age < 0f) return;
            float t = age / _life;
            if (t >= 1f) { Destroy(gameObject); return; }
            float grow = t < 0.15f ? Mathf.SmoothStep(0.2f, 1f, t / 0.15f) : Mathf.Lerp(1f, 1.35f, (t - 0.15f) / 0.85f);
            float shrink = t > 0.7f ? Mathf.Lerp(1f, 0.6f, (t - 0.7f) / 0.3f) : 1f;
            transform.localScale = Vector3.one * (_size * grow * shrink);
            float drag = Mathf.Lerp(1f, 0.25f, t);
            transform.position += _vel * (drag * Time.deltaTime);
            var c = Color.Lerp(_hot, _cold, Mathf.Clamp01(t * 2.2f));
            c.a *= t < 0.6f ? 1f : 1f - (t - 0.6f) / 0.4f;
            _mpb.SetColor(BaseColorId, c);
            _mpb.SetColor(ColorId, c);
            _r.SetPropertyBlock(_mpb);
        }
    }

    /// <summary>바닥 충격 고리: 0.35초 동안 반경까지 퍼지며 옅어진다</summary>
    public sealed class ShockRing : MonoBehaviour
    {
        float _born, _radius;
        Color _color;
        Renderer _r;
        MaterialPropertyBlock _mpb;
        const float Life = 0.35f;

        public static void Spawn(Vector3 pos, float radius, Color c)
        {
            var go = Explosives.FxFlat("ShockRing", true, c);
            go.transform.position = pos;
            go.transform.localScale = Vector3.one * 0.1f;
            var s = go.AddComponent<ShockRing>();
            s._born = Time.time; s._radius = radius; s._color = c;
            s._r = go.GetComponent<Renderer>();
            s._mpb = new MaterialPropertyBlock();
        }

        void Update()
        {
            float t = (Time.time - _born) / Life;
            if (t >= 1f) { Destroy(gameObject); return; }
            float s = Mathf.Lerp(0.2f, 1f, 1f - (1f - t) * (1f - t)) * _radius;
            transform.localScale = new Vector3(s, 1f, s);
            var c = _color;
            c.a *= 1f - t;
            _mpb.SetColor("_BaseColor", c);
            _mpb.SetColor("_Color", c);
            _r.SetPropertyBlock(_mpb);
        }
    }

    /// <summary>전기 불꽃: 길쭉한 빛 조각이 튀어 나가며 0.3초 동안 줄어든다</summary>
    public sealed class Spark : MonoBehaviour
    {
        Vector3 _vel;
        float _born;
        const float Life = 0.3f;

        public static void Spawn(Vector3 pos, Vector3 vel, Color c)
        {
            var go = Explosives.Prim(PrimitiveType.Cube, "Spark", c, 4f);
            go.transform.position = pos;
            go.transform.rotation = Quaternion.LookRotation(vel);
            go.transform.localScale = new Vector3(0.07f, 0.07f, 0.7f);
            var s = go.AddComponent<Spark>();
            s._vel = vel; s._born = Time.time;
        }

        void Update()
        {
            float t = (Time.time - _born) / Life;
            if (t >= 1f) { Destroy(gameObject); return; }
            transform.position += _vel * ((1f - t) * Time.deltaTime);
            float k = 1f - t;
            transform.localScale = new Vector3(0.07f * k, 0.07f * k, 0.7f * k);
        }
    }

    /// <summary>수류탄 위험 원: 착탄 지점 바닥에 빨간 반투명 원반 + 테두리, 터질 때가 가까울수록 빠르게 깜빡인다</summary>
    public sealed class DangerCircle : MonoBehaviour
    {
        Renderer _fill, _edge;
        MaterialPropertyBlock _mpb;
        float _born, _life;
        static readonly Color Fill = new Color(1f, 0.2f, 0.15f, 0.18f), Edge = new Color(1f, 0.3f, 0.2f, 0.8f);

        public static DangerCircle Create(Vector3 at, float radius, float life)
        {
            var go = new GameObject("DangerCircle");
            go.transform.position = at + Vector3.up * 0.05f;
            go.transform.localScale = new Vector3(radius, 1f, radius);
            var d = go.AddComponent<DangerCircle>();
            var fill = Explosives.FxFlat("Fill", false, Fill); fill.transform.SetParent(go.transform, false);
            var edge = Explosives.FxFlat("Edge", true, Edge); edge.transform.SetParent(go.transform, false);
            edge.transform.localPosition = Vector3.up * 0.01f;
            d._fill = fill.GetComponent<Renderer>(); d._edge = edge.GetComponent<Renderer>();
            d._mpb = new MaterialPropertyBlock();
            d._born = Time.time; d._life = Mathf.Max(0.1f, life);
            return d;
        }

        void Update()
        {
            float t = Mathf.Clamp01((Time.time - _born) / _life);
            float blink = 0.6f + 0.4f * Mathf.Cos((Time.time - _born) * Mathf.Lerp(6f, 30f, t));
            var f = Fill; f.a *= Mathf.Lerp(0.6f, 1.4f, t) * blink;
            var e = Edge; e.a *= blink;
            _mpb.SetColor("_BaseColor", f); _mpb.SetColor("_Color", f); _fill.SetPropertyBlock(_mpb);
            _mpb.SetColor("_BaseColor", e); _mpb.SetColor("_Color", e); _edge.SetPropertyBlock(_mpb);
        }
    }

    /// <summary>곡사·투척 예고선 (로컬 플레이어 전용): 하늘색 점선 + 착탄 원반(폭발 반경, 반투명 + 테두리) + 가운데 빛 점</summary>
    public sealed class LobPreview : MonoBehaviour
    {
        const int Dots = 20;
        Transform[] _dots;
        Transform _disc, _center;

        public static LobPreview Create()
        {
            var go = new GameObject("LobPreview");
            var p = go.AddComponent<LobPreview>();
            p._dots = new Transform[Dots];
            for (int i = 0; i < Dots; i++)
            {
                var d = Explosives.Prim(PrimitiveType.Sphere, "Dot", new Color(0.8f, 0.97f, 1f), 1.5f);
                d.transform.SetParent(go.transform, false);
                d.transform.localScale = Vector3.one * 0.13f;
                p._dots[i] = d.transform;
            }
            var disc = new GameObject("Disc");
            disc.transform.SetParent(go.transform, false);
            var fill = Explosives.FxFlat("Fill", false, new Color(0.45f, 0.9f, 1f, 0.22f)); fill.transform.SetParent(disc.transform, false);
            var edge = Explosives.FxFlat("Edge", true, new Color(0.6f, 0.95f, 1f, 0.9f)); edge.transform.SetParent(disc.transform, false);
            edge.transform.localPosition = Vector3.up * 0.01f;
            p._disc = disc.transform;
            var center = Explosives.Prim(PrimitiveType.Sphere, "Center", new Color(0.55f, 0.95f, 1f), 2.5f);
            center.transform.SetParent(go.transform, false);
            center.transform.localScale = Vector3.one * 0.3f;
            p._center = center.transform;
            go.SetActive(false);
            return p;
        }

        public void Show(Vector3 from, Vector3 to, float radius)
        {
            if (!gameObject.activeSelf) gameObject.SetActive(true);
            float phase = Mathf.Repeat(Time.time * 1.5f, 1f);       // 점선이 앞으로 흐른다
            float arc = Explosives.ArcHeight(from, to);
            for (int i = 0; i < Dots; i++)
                _dots[i].position = Explosives.ArcPoint(from, to, (i + phase) / (Dots + 1f), arc);
            bool disc = radius > 0.01f;         // 0 = 범위 원 없이 (수류탄)
            if (_disc.gameObject.activeSelf != disc) _disc.gameObject.SetActive(disc);
            _disc.position = to + Vector3.up * 0.04f;
            _disc.localScale = new Vector3(Mathf.Max(0.01f, radius), 1f, Mathf.Max(0.01f, radius));
            _center.position = to + Vector3.up * 0.15f;
            float pulse = 1f + 0.15f * Mathf.Sin(Time.time * 10f);
            _center.localScale = Vector3.one * (0.3f * pulse);
        }

        public void Hide()
        {
            if (gameObject.activeSelf) gameObject.SetActive(false);
        }
    }
}
