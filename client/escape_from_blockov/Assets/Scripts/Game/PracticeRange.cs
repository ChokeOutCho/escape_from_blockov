using System.Collections.Generic;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 오프라인 연습장 (서버 없음, 타이틀 [연습장]). 100m × 100m, 월드 (X0, Z0)부터.
    ///  - 맵: 경계벽 + 벽·낮은 구조물(올라설 수 있음)·계단. ObstacleMap.LoadCustom으로 판정, 화면은 여기서 만든다
    ///  - 과녁 10개. 맞으면 피해 숫자·히트 텍스트, 위에 DPS·합계. 체력 1000이고 1초마다 가득으로 돌아온다. 화상·기폭·끈끈이·테이저·총잡이도 서버와 같은 규칙
    ///  - 진열대: 특수 무기 전 종류 + 수류탄 상자. 2.5m 안에서 F → 바로 장착·탄 보충
    ///  - 바닥 아이템 전시: 오른쪽 아래 구석에 모든 아이템. F로 주워도 전시품은 남는다(무한 보급). 인벤토리·버리기·악세서리는 서버와 같은 규칙(ItemRules)
    ///  - 판정: 탄은 Projectile(로컬)이 과녁과 충돌하면 Hit, 폭발(유탄 직사·곡사·수류탄)은 Explode가 서버와 같은 감쇠로 계산
    /// 무기 수치는 Resources/Data/weapons.txt (서버 weapons.txt 사본)
    /// </summary>
    public sealed class PracticeRange : MonoBehaviour
    {
        public static PracticeRange Instance { get; private set; }
        public const int X0 = 10, Z0 = 10, Size = 100;
        const float FireLineZ = 8f;           // 사격선 (상대 z)
        public static Vector2 SpawnPos => new Vector2(X0 + 50f, Z0 + 2.5f);     // 바로 앞(북쪽 2.5m)이 진열대, 그 앞이 사격선
        const float WallHeight = ObstacleMap.BlockingWallMinHeight, BorderHeight = ObstacleMap.BlockingWallMinHeight + 1f;     // 못 올라가는 벽은 7m 이상
        const uint TargetIdBase = 0x7F000000u;

        struct Block { public byte Type; public int X, Z, W, H; public byte Floor; }

        // 상대 좌표 (0~100). Floor = 윗면 높이 ×0.1m (낮은 구조물만, 12 = 1.2m가 최대)
        static readonly Block[] Layout =
        {
            // 사격선 옆 엿보기 벽
            W(66, 10, 2, 6), W(32, 10, 2, 6),
            // 왼쪽 위 ㄱ자 벽
            W(10, 62, 16, 2), W(10, 64, 2, 14),
            // 가운데 틈 있는 벽
            W(38, 74, 10, 2), W(52, 74, 10, 2),
            // 기둥
            W(70, 82, 3, 3), W(84, 66, 3, 3), W(76, 92, 3, 3),
            // 올라설 수 있는 상자 (1.1m) — 점프로 올라간다
            L(80, 50, 4, 4, 11), L(87, 50, 4, 4, 11), L(56, 86, 6, 2, 11),
            // 계단 0.4 → 0.8 → 1.2m (걸어서 올라간다)
            L(20, 86, 4, 6, 4), L(24, 86, 4, 6, 8), L(28, 86, 6, 6, 12),
            // 낮은 엄폐물 (1.0m, 탄은 통과) — 움직이는 과녁 30m 앞
            L(14, 33, 6, 1, 10),
        };
        static Block W(int x, int z, int w, int h) => new Block { Type = ObstacleMap.Wall, X = x, Z = z, W = w, H = h };
        static Block L(int x, int z, int w, int h, byte f) => new Block { Type = ObstacleMap.Low, X = x, Z = z, W = w, H = h, Floor = f };

        /// <summary>과녁 정의: 이름, 중심(상대), 좌우 진폭(m), 속도(m/s), 발 높이(m)</summary>
        struct TargetDef
        {
            public string name; public float x, z, amp, speed, y;
            public TargetDef(string n, float x, float z, float amp, float speed, float y) { name = n; this.x = x; this.z = z; this.amp = amp; this.speed = speed; this.y = y; }
        }
        static readonly TargetDef[] TargetDefs =
        {
            new TargetDef("고정 10m", 40f, FireLineZ + 10f, 0f, 0f, 0f),
            new TargetDef("고정 20m", 50f, FireLineZ + 20f, 0f, 0f, 0f),
            new TargetDef("고정 35m", 60f, FireLineZ + 35f, 0f, 0f, 0f),
            new TargetDef("이동 15m", 78f, FireLineZ + 15f, 8f, 3f, 0f),
            new TargetDef("이동 30m", 25f, FireLineZ + 30f, 9f, 4.5f, 0f),
            // 높은 곳 (2026-12-11): 올라설 수 있는 상자·계단 위 (실전에서도 적이 설 수 있는 높이)
            new TargetDef("상자 위 1.1m", 82f, 52f, 0f, 0f, 1.1f),
            new TargetDef("상자 위 1.1m", 89f, 52f, 0f, 0f, 1.1f),
            new TargetDef("계단 위 1.2m", 31f, 89f, 0f, 0f, 1.2f),
            // 높은 벽 위 (조준 연습용 — 실전에서는 벽에 올라설 수 없다). 벽 앞면 바로 안쪽에 세워 앞에서 쏜 탄이 닿게 한다
            new TargetDef("벽 위 7m", 43f, 74.3f, 0f, 0f, WallHeight),
            new TargetDef("기둥 위 7m", 71.5f, 82.3f, 0f, 0f, WallHeight),
        };

        /// <summary>판정 맵을 만든다 (타이틀에서 씬을 열기 전에 — CoverManager가 게임 맵을 읽지 않게)</summary>
        public static void LoadMap()
        {
            var rects = new List<ObstacleMap.RectCell>();
            var floor = new byte[ObstacleMap.SizeX * ObstacleMap.SizeZ];
            void Add(byte type, int x, int z, int w, int h)
                => rects.Add(new ObstacleMap.RectCell { Type = type, X = x, Z = z, W = w, H = h, Cover = ObstacleMap.NoCover });
            // 경계벽 (바깥 1칸)
            Add(ObstacleMap.Wall, X0 - 1, Z0 - 1, Size + 2, 1);
            Add(ObstacleMap.Wall, X0 - 1, Z0 + Size, Size + 2, 1);
            Add(ObstacleMap.Wall, X0 - 1, Z0, 1, Size);
            Add(ObstacleMap.Wall, X0 + Size, Z0, 1, Size);
            uint hash = 2166136261u;
            foreach (var b in Layout)
            {
                Add(b.Type, X0 + b.X, Z0 + b.Z, b.W, b.H);
                hash = (hash ^ (uint)(b.X * 131 + b.Z * 7 + b.W * 3 + b.H + b.Floor)) * 16777619u;
                if (b.Type != ObstacleMap.Low) continue;
                for (int z = 0; z < b.H; z++)
                    for (int x = 0; x < b.W; x++)
                        floor[(Z0 + b.Z + z) * ObstacleMap.SizeX + X0 + b.X + x] = b.Floor;
            }
            ObstacleMap.LoadCustom(rects, floor, hash);
        }

        public sealed class Target
        {
            public uint Id;
            public string Name;
            public Vector2 Center, Pos;
            public float Amp, Speed, Phase;
            /// <summary>발 높이 (상자·계단·벽 위)</summary>
            public float BaseY;
            public Transform Root;
            public Renderer[] Bands;
            public float FlashUntil;
            // DPS: 마지막 피격 뒤 3초가 지나면 새로 센다
            public float StreakStart = -100f, LastHit = -100f, LastInterval = 0.5f;
            public int Total, Hits, LastDamage;
            public bool Moving => Amp > 0.01f;
            // 체력: 1초마다 가득으로 돌아온다. 상태 이상은 서버 ApplyOnHit·UpdateStatus와 같은 규칙
            public int Hp = TargetHp;
            public int Burn;
            public float BurnNextAt, StickyPct, StickyUntil, TaserUntil;
            public float SlowPct => Mathf.Max(Time.time < StickyUntil ? StickyPct : 0f, Time.time < TaserUntil ? 50f : 0f);
            public float Dps => Total / Mathf.Max(0.05f, LastHit - StreakStart + LastInterval);
        }

        public const int TargetHp = 1000;
        const float TargetRefill = 1f;        // 이 간격(초)마다 모든 과녁의 체력을 가득 채운다
        const int MaxBurn = 5;                // 서버 MAX_BURN
        const float BurnDamage = 1f;          // 서버 game_config.txt burn_damage
        const float SlowSeconds = 0.5f;
        float _refillAt;
        bool _quickReady;

        struct RackItem { public Vector2 Pos; public byte WeaponId; public Transform Model; public bool Crate; }
        struct Pending { public float At; public Vector3 Pos; public WeaponDef W; }

        public readonly List<Target> Targets = new List<Target>();
        readonly List<RackItem> _rack = new List<RackItem>();
        readonly List<Pending> _pending = new List<Pending>();
        readonly List<(Vector3 pos, string text)> _floorLabels = new List<(Vector3, string)>();
        GameController _gc;
        int _nearRack = -1;
        float _lastTake = -10f;
        MaterialPropertyBlock _mpb;
        static readonly Color TargetRed = new Color(0.9f, 0.22f, 0.2f), TargetWhite = new Color(0.95f, 0.93f, 0.88f);

        void Awake() => Instance = this;

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        void Start()
        {
            _gc = GetComponent<GameController>();
            _mpb = new MaterialPropertyBlock();
            BuildScene();
            BuildTargets();
            BuildRack();
            BuildGroundItems();
        }

        ////////////////////////////////////////////////////////////////
        // 화면
        ////////////////////////////////////////////////////////////////
        GameObject Box(string name, Vector3 center, Vector3 size, Color c, bool occluder, Transform parent)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(go.GetComponent<Collider>());
            RuntimeMaterials.Apply(go);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.position = center;
            go.transform.localScale = size;
            var r = go.GetComponent<Renderer>();
            Explosives.SetColor(r, c);
            if (occluder) OccluderFade.Apply(r);
            return go;
        }

        void BuildScene()
        {
            var root = new GameObject("PracticeRange").transform;
            float cx = X0 + Size * 0.5f, cz = Z0 + Size * 0.5f;
            // 바깥 바닥(어둡게)과 연습장 바닥(모래색)
            var outer = Box("Outside", new Vector3(cx, -0.16f, cz), new Vector3(Size * 4f, 0.1f, Size * 4f), new Color(0.22f, 0.19f, 0.15f), false, root);
            outer.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            Box("Ground", new Vector3(cx, -0.1f, cz), new Vector3(Size, 0.2f, Size), new Color(0.66f, 0.58f, 0.38f), false, root);
            // 5m 격자 (옅은 줄)
            var grid = new Color(0.58f, 0.5f, 0.32f);
            for (int i = 5; i < Size; i += 5)
            {
                Box("GridX", new Vector3(X0 + i, 0.005f, cz), new Vector3(0.06f, 0.01f, Size), grid, false, root);
                Box("GridZ", new Vector3(cx, 0.005f, Z0 + i), new Vector3(Size, 0.01f, 0.06f), grid, false, root);
            }
            // 사격선과 거리 표시선
            Box("FireLine", new Vector3(cx, 0.01f, Z0 + FireLineZ), new Vector3(Size, 0.02f, 0.25f), new Color(0.95f, 0.85f, 0.3f), false, root);
            _floorLabels.Add((new Vector3(X0 + 4f, 0f, Z0 + FireLineZ), "사격선"));
            foreach (int d in new[] { 10, 15, 20, 30, 35 })
            {
                Box($"Dist{d}", new Vector3(X0 + 4f, 0.01f, Z0 + FireLineZ + d), new Vector3(6f, 0.02f, 0.15f), new Color(0.95f, 0.95f, 0.9f), false, root);
                _floorLabels.Add((new Vector3(X0 + 4f, 0f, Z0 + FireLineZ + d), $"{d}m"));
            }
            // 경계벽
            var border = new Color(0.5f, 0.42f, 0.32f);
            Box("BorderS", new Vector3(cx, BorderHeight * 0.5f, Z0 - 0.5f), new Vector3(Size + 2, BorderHeight, 1), border, true, root);
            Box("BorderN", new Vector3(cx, BorderHeight * 0.5f, Z0 + Size + 0.5f), new Vector3(Size + 2, BorderHeight, 1), border, true, root);
            Box("BorderW", new Vector3(X0 - 0.5f, BorderHeight * 0.5f, cz), new Vector3(1, BorderHeight, Size), border, true, root);
            Box("BorderE", new Vector3(X0 + Size + 0.5f, BorderHeight * 0.5f, cz), new Vector3(1, BorderHeight, Size), border, true, root);
            // 구조물
            foreach (var b in Layout)
            {
                bool wall = b.Type == ObstacleMap.Wall;
                float h = wall ? WallHeight : b.Floor * 0.1f;
                var c = wall ? new Color(0.62f, 0.52f, 0.38f) : new Color(0.74f, 0.6f, 0.4f);
                Box(wall ? "Wall" : "Low", new Vector3(X0 + b.X + b.W * 0.5f, h * 0.5f, Z0 + b.Z + b.H * 0.5f), new Vector3(b.W, h, b.H), c, true, root);
            }
        }

        void BuildTargets()
        {
            for (int i = 0; i < TargetDefs.Length; i++)
            {
                var d = TargetDefs[i];
                var t = new Target
                {
                    Id = TargetIdBase + (uint)i + 1,
                    Name = d.name,
                    Center = new Vector2(X0 + d.x, Z0 + d.z),
                    Amp = d.amp, Speed = d.speed, BaseY = d.y,
                };
                t.Pos = t.Center;
                var root = new GameObject("Target_" + d.name).transform;
                root.position = new Vector3(t.Pos.x, t.BaseY, t.Pos.y);
                float r = GameSession.CharacterRadius;
                // 받침 · 몸통(빨강/흰 띠) · 머리
                Part(root, PrimitiveType.Cylinder, new Vector3(0, 0.05f, 0), new Vector3(r * 2.6f, 0.05f, r * 2.6f), new Color(0.3f, 0.3f, 0.32f));
                var bands = new List<Renderer>();
                for (int k = 0; k < 4; k++)
                    bands.Add(Part(root, PrimitiveType.Cylinder, new Vector3(0, 0.25f + k * 0.35f, 0), new Vector3(r * 2f, 0.175f, r * 2f), k % 2 == 0 ? TargetRed : TargetWhite));
                bands.Add(Part(root, PrimitiveType.Sphere, new Vector3(0, 1.75f, 0), Vector3.one * 0.55f, TargetWhite));
                t.Bands = bands.ToArray();
                t.Root = root;
                if (t.Moving)
                {
                    // 레일
                    var rail = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    Destroy(rail.GetComponent<Collider>());
                    RuntimeMaterials.Apply(rail);
                    rail.transform.position = new Vector3(t.Center.x, 0.02f, t.Center.y);
                    rail.transform.localScale = new Vector3(t.Amp * 2f + 1f, 0.04f, 0.3f);
                    Explosives.SetColor(rail.GetComponent<Renderer>(), new Color(0.35f, 0.33f, 0.3f));
                }
                Targets.Add(t);
            }
        }

        Renderer Part(Transform parent, PrimitiveType type, Vector3 local, Vector3 scale, Color c)
        {
            var go = GameObject.CreatePrimitive(type);
            Destroy(go.GetComponent<Collider>());
            RuntimeMaterials.Apply(go);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = local;
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            Explosives.SetColor(r, c);
            return r;
        }

        void BuildRack()
        {
            var ids = new List<byte>();
            foreach (var kv in GameSession.Weapons) if (kv.Value.Slot == GameSession.SlotSpecial) ids.Add(kv.Key);
            ids.Sort((p, q) => { int c = GameSession.WeaponClass(p).CompareTo(GameSession.WeaponClass(q)); return c != 0 ? c : p.CompareTo(q); });     // v17: 무기군끼리 (균형 · 화력 · 속사)
            // v16 (29.6): 투척(수류탄·연막탄)·방탄복3·가방3 상자
            var gear = new List<byte>();
            foreach (var kv in GameSession.Weapons) if (kv.Value.Kind == 2 || kv.Value.Kind == 3) gear.Add(kv.Key);
            gear.Sort();
            foreach (byte gid in new byte[] { 32, 42 }) if (GameSession.Item(gid) != null) gear.Add(gid);
            int n = ids.Count + gear.Count;
            if (n == 0) return;
            // 스폰 바로 앞, 가운데 맞춤
            float step = 1.3f, w = n * step;
            var start = new Vector2(SpawnPos.x - (n - 1) * step * 0.5f, SpawnPos.y + 2.5f);
            Box("WeaponRack", new Vector3(start.x + (w - step) * 0.5f, 0.35f, start.y), new Vector3(w, 0.7f, 0.9f), new Color(0.35f, 0.27f, 0.2f), false, null);
            for (int i = 0; i < n; i++)
            {
                bool crate = i >= ids.Count;
                var p = new Vector2(start.x + i * step, start.y);
                var model = crate
                    ? Box("GearCrate", new Vector3(p.x, 0.95f, p.y), new Vector3(0.7f, 0.5f, 0.5f), CrateColor(gear[i - ids.Count]), false, null)
                    : Box("RackGun", new Vector3(p.x, 1.05f, p.y), GunScale(ids[i]), new Color(0.2f, 0.22f, 0.25f), false, null);
                _rack.Add(new RackItem { Pos = p, WeaponId = crate ? gear[i - ids.Count] : ids[i], Model = model.transform, Crate = crate });
            }
        }

        /// <summary>바닥 아이템 전시 (사격선 오른쪽 구석): items.txt의 모든 아이템을 종류별로 줄 세운다. 줄 간격은 쿼터뷰에서 앞뒤 아이콘이 겹치지 않는 거리</summary>
        void BuildGroundItems()
        {
            if (_gc == null || _gc.Ground == null) return;
            const int Cols = 18;
            const float Left = 70f, Step = 1.6f, RowGap = 2.4f;
            var groups = new (string name, byte[] cats)[]
            {
                ("총기", new[] { Blockov.Net.NetConst.CatGun }),
                ("소모품 · 장비", new[] { Blockov.Net.NetConst.CatThrow, Blockov.Net.NetConst.CatHeal, Blockov.Net.NetConst.CatVest, Blockov.Net.NetConst.CatBag }),
                ("무기 악세서리", new[] { Blockov.Net.NetConst.CatAcc }),
                ("방탄복 · 가방 악세서리", new[] { Blockov.Net.NetConst.CatAccVest, Blockov.Net.NetConst.CatAccBag }),
                ("보조장비", new[] { Blockov.Net.NetConst.CatGear }),
            };
            float z = 1.5f;
            foreach (var g in groups)
            {
                var ids = new List<byte>();
                foreach (var kv in GameSession.Items) if (System.Array.IndexOf(g.cats, kv.Value.Cat) >= 0) ids.Add(kv.Key);
                if (ids.Count == 0) continue;
                bool gun = g.cats[0] == Blockov.Net.NetConst.CatGun;
                if (gun) ids.Sort((p, q) => { int c = GameSession.WeaponClass(p).CompareTo(GameSession.WeaponClass(q)); return c != 0 ? c : p.CompareTo(q); });     // 무기군끼리
                else ids.Sort();
                _floorLabels.Add((new Vector3(X0 + Left - 2f, 0f, Z0 + z), g.name));
                for (int i = 0; i < ids.Count; i++)
                    _gc.Ground.PlaceLocal(ItemRules.Make(ids[i], 1), new Vector2(X0 + Left + i % Cols * Step, Z0 + z + i / Cols * RowGap), true);
                z += ((ids.Count - 1) / Cols + 1) * RowGap + (gun ? 0.5f : 0f);      // 총 아이콘은 더 크다
            }
        }

        static Color CrateColor(byte id)
        {
            var d = GameSession.Item(id);
            if (d == null) return new Color(0.3f, 0.42f, 0.22f);
            if (d.Cat == Blockov.Net.NetConst.CatVest) return new Color(0.25f, 0.3f, 0.45f);
            if (d.Cat == Blockov.Net.NetConst.CatBag) return new Color(0.5f, 0.36f, 0.2f);
            return id == 8 ? new Color(0.6f, 0.6f, 0.62f) : new Color(0.3f, 0.42f, 0.22f);
        }

        static Vector3 GunScale(byte id)
        {
            return CharacterView.GunSize(id);
        }

        ////////////////////////////////////////////////////////////////
        // 진행
        ////////////////////////////////////////////////////////////////
        void Update()
        {
            float now = Time.time;
            bool refill = now >= _refillAt;
            if (refill) _refillAt = now + TargetRefill;
            foreach (var t in Targets)
            {
                UpdateBurn(t, now);
                if (refill) t.Hp = TargetHp;
                if (t.Moving)
                {
                    // 왕복 (속도 일정): 삼각파
                    float period = 4f * t.Amp / t.Speed;
                    t.Phase += Time.deltaTime * (1f - t.SlowPct / 100f);      // 끈끈이·테이저에 맞으면 느려진다
                    float k = Mathf.PingPong(t.Phase / period * 4f, 2f) - 1f;
                    t.Pos = new Vector2(t.Center.x + k * t.Amp, t.Center.y);
                    t.Root.position = new Vector3(t.Pos.x, t.BaseY, t.Pos.y);
                }
                bool flash = now < t.FlashUntil;
                for (int i = 0; i < t.Bands.Length; i++)
                {
                    var baseColor = i == t.Bands.Length - 1 ? TargetWhite : (i % 2 == 0 ? TargetRed : TargetWhite);
                    _mpb.SetColor("_BaseColor", flash ? Color.white : baseColor);
                    _mpb.SetColor("_Color", flash ? Color.white : baseColor);
                    _mpb.SetColor("_EmissionColor", flash ? Color.white * 0.6f : Color.black);
                    t.Bands[i].SetPropertyBlock(_mpb);
                }
                // 맞으면 살짝 흔들린다
                float wob = Mathf.Max(0f, t.FlashUntil + 0.15f - now) * 60f;
                t.Root.rotation = Quaternion.Euler(Mathf.Sin(now * 60f) * wob, 0f, 0f);
            }

            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                if (now < _pending[i].At) continue;
                var p = _pending[i];
                _pending.RemoveAt(i);
                Explode(p.Pos, p.W);
            }

            UpdateRack();
        }

        void UpdateRack()
        {
            float spin = Time.time * 40f;
            foreach (var it in _rack) if (it.Model != null && !it.Crate) it.Model.rotation = Quaternion.Euler(0, spin, 0);
            _nearRack = -1;
            if (_gc == null || _gc.LocalView == null) return;
            var me = _gc.LocalView.PosXZ;
            float best = GameSession.RackRange * GameSession.RackRange;
            for (int i = 0; i < _rack.Count; i++)
            {
                float d = (_rack[i].Pos - me).sqrMagnitude;
                if (d <= best) { best = d; _nearRack = i; }
            }
            if (_nearRack < 0) return;
            bool press = false;
#if ENABLE_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            press = kb != null && kb.fKey.wasPressedThisFrame;
#endif
            if (!press || Time.time - _lastTake < 0.3f) return;
            if (_gc.Ground != null && _gc.Ground.NearestDistance <= RackDistance) return;      // 바닥 아이템이 더 가까우면 F는 줍기
            _lastTake = Time.time;
            var item = _rack[_nearRack];
            if (GameSession.Bandages < GameSession.MaxBandages) GameSession.Bandages = GameSession.MaxBandages;
            if (item.Crate)
            {
                var d = GameSession.Item(item.WeaponId);
                if (d != null && d.Cat == Blockov.Net.NetConst.CatVest) TakeEquip(Blockov.Net.NetConst.EquipVest, d.Id, d.V2);
                else if (d != null && d.Cat == Blockov.Net.NetConst.CatBag) TakeEquip(Blockov.Net.NetConst.EquipBag, d.Id, 0);
                else
                {
                    // 투척 칸: 다른 종류가 들어 있으면 인벤토리로
                    var cur = GameSession.Equip[Blockov.Net.NetConst.EquipThrow];
                    if (!cur.Empty && cur.Id != item.WeaponId) GameSession.AddLocal(cur.Id, cur.Count);
                    GameSession.SetThrowSlot(item.WeaponId, d != null ? d.Stack : GameSession.MaxGrenades);
                }
            }
            else if (GameSession.Weapons.TryGetValue(item.WeaponId, out var w))
            {
                // 빈 주무기 칸 → 들고 있는 주무기 칸 → 1번 순서로 넣고 바로 든다 (이미 가진 총이면 그 총을 든다)
                if (_gc.Local != null) { _gc.Local.CancelBandagePublic(); _gc.Local.StopSpin(); }
                GameSession.Reloading = false;
                byte slot = GameSession.SpecialWeaponId == w.Id || GameSession.SpecialWeaponId == 0 ? GameSession.SlotSpecial
                    : GameSession.Main2WeaponId == w.Id || GameSession.Main2WeaponId == 0 || GameSession.Equipped == GameSession.SlotMain2 ? GameSession.SlotMain2
                    : GameSession.SlotSpecial;
                TakeEquip(GameSession.EquipIndexOf(slot), w.Id, 0);
                GameSession.Equipped = slot;
                GameSession.RefreshLocal();
                GameSession.Ammo[GameSession.SlotIndex(slot)] = w.MagazineSize;
                if (_gc.LocalView != null) _gc.LocalView.WeaponId = w.Id;
            }
            SoundManager.Play(SoundManager.Rack, 0.8f);
        }

        ////////////////////////////////////////////////////////////////
        // 인벤토리 (서버 HandlePickup·HandleItemMove 대신. 규칙은 ItemRules)
        ////////////////////////////////////////////////////////////////
        const float DropLife = 60f;           // 버린 것이 사라지는 시간 (진영전과 같음)
        readonly List<GameSession.ItemStack> _tmp = new List<GameSession.ItemStack>(), _over = new List<GameSession.ItemStack>();
        string _note;
        float _noteUntil;

        /// <summary>F 대상 진열대까지 거리 (없으면 무한대)</summary>
        public float RackDistance => _nearRack >= 0 && _gc != null && _gc.LocalView != null ? Vector2.Distance(_rack[_nearRack].Pos, _gc.LocalView.PosXZ) : float.MaxValue;

        /// <summary>바닥 아이템 줍기: 알아서 장착, 자리가 없으면 인벤토리. 바꿔 든 것은 발밑에. 전시품은 한 묶음을 가득 준다</summary>
        public void Pickup(GroundItemManager.Info i)
        {
            var d = GameSession.Item(i.S.Id);
            if (d == null || _gc.Ground == null) return;
            var s = i.Display ? ItemRules.Make(d.Id, Mathf.Max(1, d.Stack), d.Cat == Blockov.Net.NetConst.CatVest ? d.V2 : (ushort)0) : ItemRules.Copy(i.S);
            _tmp.Clear(); _tmp.Add(s);
            if (!Move(Blockov.Net.NetConst.LocContainer, Blockov.Net.NetConst.LocAuto, 0))
            {
                _note = d.Cat == Blockov.Net.NetConst.CatHeal ? "더 가질 수 없습니다" : "넣을 자리가 없습니다";
                _noteUntil = Time.time + 1.5f;
                return;
            }
            if (!i.Display) _gc.Ground.RemoveLocal(i.Id);
            foreach (var r in _tmp)
            {
                if (r.Id != s.Id || r.Count >= s.Count) Drop(r);                                       // 바꿔 든 것
                else if (!i.Display) _gc.Ground.PlaceLocal(r, i.Pos, false, DropLife);                 // 다 못 넣음: 제자리에
            }
            DropOver();
            SoundManager.Play(SoundManager.Rack, 0.6f);
        }

        /// <summary>장비창 끌어다 놓기 (GameSession.SendItemMove)</summary>
        public void ItemMove(byte from, byte to, byte count)
        {
            _tmp.Clear();
            bool ground = to == Blockov.Net.NetConst.LocGround;
            if (Move(from, ground ? Blockov.Net.NetConst.LocContAny : to, count, ground) && ground) foreach (var s in _tmp) Drop(s);
            DropOver();
        }

        bool Move(byte from, byte to, int count, bool useTmp = true)
        {
            _over.Clear();
            byte slot = GameSession.Equipped, gun = GameSession.WeaponId;
            if (!GameSession.MoveLocal(useTmp ? _tmp : null, from, to, count, _over)) return false;
            if (_gc.Local != null)
            {
                if (GameSession.Equipped != slot || GameSession.WeaponId != gun) { _gc.Local.CancelBandagePublic(); _gc.Local.StopSpin(); GameSession.Reloading = false; }
                _gc.Local.OnInventory();
            }
            return true;
        }

        void DropOver() { foreach (var s in _over) Drop(s); _over.Clear(); }

        /// <summary>발 주변 0.8~1.4m, 벽에 막히지 않은 자리 (없으면 발밑)</summary>
        void Drop(GameSession.ItemStack s)
        {
            if (s.Empty || _gc.Ground == null || _gc.LocalView == null) return;
            var me = _gc.LocalView.PosXZ;
            var at = me;
            for (int k = 0; k < 8; k++)
            {
                float a = Random.value * Mathf.PI * 2f, r = Random.Range(0.8f, 1.4f);
                var p = me + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
                if (ObstacleMap.RaycastBullet(me, p) <= 1f) continue;
                at = p;
                break;
            }
            _gc.Ground.PlaceLocal(ItemRules.Copy(s), at, false, DropLife);
        }

        /// <summary>진열대에서 장비 칸으로. 같은 것이면 내구도만 채우고, 다른 것이면 바꾼다 (악세서리를 끼운 것만 발밑에 남긴다)</summary>
        void TakeEquip(int e, byte id, ushort dur)
        {
            var old = GameSession.Equip[e];
            if (!old.Empty && old.Id == id) { GameSession.Equip[e].Dur = dur; GameSession.RefreshLocal(); return; }
            _tmp.Clear(); _tmp.Add(ItemRules.Make(id, 1, dur));
            if (!Move(Blockov.Net.NetConst.LocContainer, (byte)(Blockov.Net.NetConst.LocEquip + e), 0)) return;
            foreach (var s in _tmp) if (s.Acc != null && System.Array.Exists(s.Acc, v => v != 0)) Drop(s);
            DropOver();
        }

        ////////////////////////////////////////////////////////////////
        // 판정
        ////////////////////////////////////////////////////////////////
        /// <summary>내 탄이 과녁에 맞음 (Projectile)</summary>
        public void Hit(Target t, int damage, Vector2 at, WeaponDef w)
        {
            if (damage <= 0) return;
            float now = Time.time;
            // 서버 순서: 기폭 추가 피해 → 피해 → (살아 있으면) 화상·끈끈이·테이저. 기폭이 터진 발은 화상을 새로 붙이지 않는다
            int bonus = 0;
            if (w != null && w.Detonate && t.Burn >= 4) { bonus = t.Burn * 2; t.Burn = 0; }
            damage += bonus;
            if (now - t.LastHit > 3f) { t.StreakStart = now; t.Total = 0; t.Hits = 0; }
            t.Total += damage;
            t.Hits++;
            t.LastHit = now;
            t.LastDamage = damage;
            if (w != null) t.LastInterval = Mathf.Max(0.05f, w.FireIntervalMs / 1000f);
            t.FlashUntil = now + 0.08f;
            if (_gc != null) _gc.ShowPracticeHit(t.Id, new Vector3(t.Pos.x, t.BaseY, t.Pos.y), damage);
            Damage(t, damage);
            if (t.Hp <= 0 || w == null) return;
            if (w.Incendiary && bonus == 0)
            {
                if (t.Burn == 0) t.BurnNextAt = now + 1f;
                t.Burn = Mathf.Min(MaxBurn, t.Burn + 1);
            }
            if (w.StickyPct > 0)
            {
                if (now >= t.StickyUntil || w.StickyPct >= t.StickyPct) t.StickyPct = w.StickyPct;
                t.StickyUntil = now + SlowSeconds;
            }
            if (w.Taser) t.TaserUntil = now + SlowSeconds;
        }

        /// <summary>체력을 깎는다. 0이 되면 KILL! (다음 1초 갱신 때 다시 가득)</summary>
        void Damage(Target t, int damage)
        {
            if (t.Hp <= 0) return;
            t.Hp = Mathf.Max(0, t.Hp - damage);
            if (t.Hp > 0) return;
            t.Burn = 0; t.StickyUntil = t.TaserUntil = 0f;
            if (_gc != null) _gc.ShowPracticeKill(t.Id, new Vector3(t.Pos.x, t.BaseY, t.Pos.y));
        }

        /// <summary>화상: 1초마다 화상 수만큼 피해를 주고 1 줄어든다</summary>
        void UpdateBurn(Target t, float now)
        {
            if (t.Burn == 0 || now < t.BurnNextAt) return;
            t.BurnNextAt = now + 1f;
            int dmg = Mathf.Max(1, Mathf.FloorToInt(t.Burn * BurnDamage + 0.5f));
            t.Burn--;
            if (now - t.LastHit <= 3f) t.Total += dmg;
            if (_gc != null) _gc.ShowPracticeHit(t.Id, new Vector3(t.Pos.x, t.BaseY, t.Pos.y), dmg, true);
            Damage(t, dmg);
        }

        /// <summary>총잡이: 권총으로 바꾸면 준비, 다음 한 발만 피해 +30% (서버 quickReady)</summary>
        public void OnSwitchWeapon() { var w = GameSession.MyWeapon; _quickReady = w != null && w.Quickdraw; }
        public WeaponDef ShotWeapon(WeaponDef w)
        {
            bool quick = _quickReady && w.Quickdraw;
            _quickReady = false;
            if (!quick) return w;
            w = w.Clone();
            w.Damage = (ushort)Mathf.FloorToInt(w.Damage * 1.3f + 0.5f);
            return w;
        }

        /// <summary>폭발: 서버와 같은 감쇠 (피해 × (1 − 0.7 × 거리/반경), 최소 blast_min_mult). 거리는 과녁 발 + 1m 기준 3D, 벽에 막히면 없음</summary>
        public void Explode(Vector3 pos, WeaponDef w)
        {
            if (w == null) return;
            float radius = Mathf.Max(0.5f, w.BlastRadius);
            if (w.Kind == 3) { SmokeCloud.Spawn(new Vector3(pos.x, Mathf.Max(0f, pos.y - 0.15f), pos.z), radius, 20f); return; }     // v16 연막: 피해 없음
            Explosives.SpawnExplosion(pos, radius, w.Kind == 2);
            SoundManager.PlayAt(SoundManager.CoverBreak, new Vector2(pos.x, pos.z));
            var p2 = new Vector2(pos.x, pos.z);
            foreach (var t in Targets)
            {
                float d = Vector3.Distance(pos, new Vector3(t.Pos.x, t.BaseY + 1f, t.Pos.y));
                if (d > radius) continue;
                if (t.BaseY < WallHeight - 0.1f && ObstacleMap.RaycastBullet(p2, t.Pos) <= 1f) continue;      // 벽 뒤 (벽 위 과녁은 위에서 막히지 않음)
                float mult = Mathf.Max(GameSession.BlastMinMult, 1f - 0.7f * d / radius);
                int dmg = Mathf.Max(1, Mathf.RoundToInt(w.Damage * mult));
                Hit(t, dmg, t.Pos, w);
            }
        }

        public void ScheduleExplosion(Vector3 pos, WeaponDef w, float delay)
        {
            _pending.Add(new Pending { At = Time.time + Mathf.Max(0f, delay), Pos = pos, W = w });
        }

        ////////////////////////////////////////////////////////////////
        // 화면 글자
        ////////////////////////////////////////////////////////////////
        void OnGUI()
        {
            if (_gc == null) return;
            var cam = _gc.Rig != null ? _gc.Rig.GetComponent<Camera>() : Camera.main;
            UiKit.Begin();
            if (cam != null)
            {
                var label = UiKit.Sized(UiKit.LabelCenter, 14);
                foreach (var fl in _floorLabels)
                {
                    var sp = cam.WorldToScreenPoint(fl.pos);
                    if (sp.z < 0) continue;
                    UiKit.ShadowLabel(new Rect(sp.x - UiKit.Px(120), Screen.height - sp.y - UiKit.Px(10), UiKit.Px(240), UiKit.Px(20)), fl.text, label, new Color(1f, 1f, 0.85f, 0.9f));
                }
                var name = UiKit.Sized(UiKit.LabelCenter, 14);
                var dps = new GUIStyle(UiKit.Sized(UiKit.LabelCenter, 17)) { fontStyle = FontStyle.Bold, richText = true };
                foreach (var t in Targets)
                {
                    var sp = cam.WorldToScreenPoint(new Vector3(t.Pos.x, t.BaseY + 2.4f, t.Pos.y));
                    if (sp.z < 0) continue;
                    float y = Screen.height - sp.y;
                    float age = Time.time - t.LastHit;
                    if (age < 6f)
                    {
                        float a = age < 3f ? 1f : Mathf.Clamp01((6f - age) / 3f);
                        float dur = t.LastHit - t.StreakStart + t.LastInterval;
                        var r = new Rect(sp.x - UiKit.Px(110), y - UiKit.Px(54), UiKit.Px(220), UiKit.Px(48));
                        UiKit.Panel(r, 0.5f * a);
                        UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(2), r.width, UiKit.Px(24)), $"DPS {t.Dps:0.0}", dps, new Color(1f, 0.9f, 0.35f, a));
                        UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(25), r.width, UiKit.Px(20)), $"합 {t.Total} · {t.Hits}발 · {dur:0.0}초", label, new Color(1f, 1f, 1f, 0.85f * a));
                    }
                    UiKit.ShadowLabel(new Rect(sp.x - 80, y - UiKit.Px(4), 160, UiKit.Px(20)), t.Name, name, new Color(1f, 1f, 1f, 0.8f));
                    // 체력 바 + 상태 이상
                    var hb = new Rect(sp.x - UiKit.Px(55), y + UiKit.Px(17), UiKit.Px(110), UiKit.Px(12));
                    UiKit.Rect(hb, new Color(0f, 0f, 0f, 0.6f));
                    float hk = t.Hp / (float)TargetHp;
                    UiKit.Rect(new Rect(hb.x + 1, hb.y + 1, (hb.width - 2) * hk, hb.height - 2), hk > 0.5f ? new Color(0.35f, 0.8f, 0.35f) : hk > 0.25f ? new Color(0.95f, 0.75f, 0.25f) : new Color(0.9f, 0.3f, 0.25f));
                    UiKit.ShadowLabel(new Rect(hb.x, hb.y - UiKit.Px(3), hb.width, UiKit.Px(18)), $"{t.Hp}", UiKit.Sized(UiKit.LabelCenter, 11));
                    string st = t.Burn > 0 ? $"화상 {t.Burn}" : "";
                    if (t.SlowPct > 0f) st += (st.Length > 0 ? " · " : "") + $"둔화 -{t.SlowPct:0}%";
                    if (st.Length > 0) UiKit.ShadowLabel(new Rect(sp.x - UiKit.Px(100), hb.yMax, UiKit.Px(200), UiKit.Px(18)), st, UiKit.Sized(UiKit.LabelCenter, 12), new Color(1f, 0.6f, 0.3f));
                }
                if (_nearRack >= 0)
                {
                    var it = _rack[_nearRack];
                    var sp = cam.WorldToScreenPoint(new Vector3(it.Pos.x, 1.6f, it.Pos.y));
                    if (sp.z > 0)
                    {
                        string what = GameSession.ItemName(it.WeaponId);
                        var r = new Rect(sp.x - UiKit.Px(120), Screen.height - sp.y - UiKit.Px(36), UiKit.Px(240), UiKit.Px(30));
                        UiKit.Panel(r, 0.6f);
                        UiKit.ShadowLabel(r, $"<b>F</b>  {what}", new GUIStyle(UiKit.Sized(UiKit.LabelCenter, 16)) { richText = true });
                    }
                }
            }

            // 위쪽 안내 + 나가기
            float w = UiKit.Px(620), h = UiKit.Px(40);
            var top = new Rect((Screen.width - w) * 0.5f, UiKit.Px(10), w, h);
            UiKit.Panel(top, 0.55f);
            UiKit.ShadowLabel(top, "<b>연습장</b>  <color=#cccccc>F 무기·아이템 · Tab 장비창 · Esc 뒤 [타이틀로]</color>",
                              new GUIStyle(UiKit.Sized(UiKit.LabelCenter, 16)) { richText = true });
            if (_note != null && Time.time < _noteUntil)
                UiKit.ShadowLabel(new Rect(0, Screen.height * 0.62f, Screen.width, UiKit.Px(26)), _note, UiKit.Sized(UiKit.LabelCenter, 18), new Color(1f, 0.85f, 0.4f));
            if (!CameraRig.PointerLocked || TouchControls.Active)
            {
                if (GUI.Button(new Rect(UiKit.Px(12), UiKit.Px(10), UiKit.Px(140), UiKit.Px(40)), "타이틀로", UiKit.Sized(UiKit.Button, 18)))
                    _gc.ReturnToTitle();
            }
        }
    }
}
