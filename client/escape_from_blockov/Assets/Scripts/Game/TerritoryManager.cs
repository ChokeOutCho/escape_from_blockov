using System.Collections.Generic;
using Blockov.Net;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v8 진영전 월드 표시 (game-spec 18.11). 데이터는 WarSession.
    ///  - 바닥: 구역 소유 10x10 오버레이(진영색, 옅게)
    ///  - 전선: 소유가 다른 구역 사이 변을 따라 높이 1.5m 반투명 빛 띠(양쪽 진영색)
    ///  - 깃발: 깃대 + 소유 진영 색 깃발 + 바닥 원(반지름 = 점령 범위 3m), 게이지만큼 공격 진영 색 원이 커진다
    ///  - 알림: 점령·상실, 내 구역 공격받는 중(구역마다 10초에 1번), 고립
    /// </summary>
    public sealed class TerritoryManager : MonoBehaviour
    {
        const string FxMaterialPath = "Materials/M_FxTransparent";
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");

        public struct Notice { public string Text; public float Time; public Color Color; }
        public readonly List<Notice> Notices = new List<Notice>();

        sealed class FlagView
        {
            public int Region;
            public Transform Root, Banner, Disc, Gauge;
            public Renderer BannerR, DiscR, GaugeR;
        }

        Material _fx;
        Texture2D _overlayTex;
        GameObject _overlay;
        readonly List<GameObject> _strips = new List<GameObject>();
        readonly List<FlagView> _flags = new List<FlagView>();
        int _flagCountBuilt = -1;
        readonly byte[] _drawnOwner = new byte[WarSession.Regions];
        bool _built;
        readonly float[] _lastAttackNotice = new float[WarSession.Regions];
        readonly double[] _isoNoticed = new double[WarSession.Regions];
        MaterialPropertyBlock _mpb;

        void Awake()
        {
            _mpb = new MaterialPropertyBlock();
            _fx = Resources.Load<Material>(FxMaterialPath);
            if (_fx == null) _fx = RuntimeMaterials.Lit;
            for (int i = 0; i < _lastAttackNotice.Length; i++) _lastAttackNotice[i] = -100f;
            WarSession.RegionOwnerChanged += OnOwnerChanged;
        }

        void OnDestroy()
        {
            WarSession.RegionOwnerChanged -= OnOwnerChanged;
            if (_overlayTex != null) Destroy(_overlayTex);
        }

        void AddNotice(string text, Color c)
        {
            Notices.Add(new Notice { Text = text, Time = Time.time, Color = c });
            if (Notices.Count > 4) Notices.RemoveAt(0);
        }

        void OnOwnerChanged(int r, byte old, byte now)
        {
            if (now == GameSession.MyTeam) AddNotice($"{WarSession.Label(r)} 점령!", GameSession.TeamColor(now));
            else if (old == GameSession.MyTeam) AddNotice($"{WarSession.Label(r)} 상실", new Color(1f, 0.6f, 0.5f));
        }

        void Update()
        {
            Notices.RemoveAll(n => Time.time - n.Time > 5f);
            if (!WarSession.Known) return;

            if (!_built) BuildOverlay();
            bool ownerChanged = false;
            for (int r = 0; r < WarSession.Regions; r++)
                if (_drawnOwner[r] != WarSession.Owner[r]) { ownerChanged = true; break; }
            if (ownerChanged || !_built)
            {
                _built = true;
                for (int r = 0; r < WarSession.Regions; r++) _drawnOwner[r] = WarSession.Owner[r];
                PaintOverlay();
                RebuildStrips();
            }
            if (_flagCountBuilt != WarSession.Flags.Count) BuildFlags();
            UpdateFlags();
            CheckAlerts();
        }

        // 내 구역 공격받는 중 / 고립 알림
        void CheckAlerts()
        {
            var net = NetworkManager.Instance;
            double now = net != null ? net.EstServerNow : 0;
            for (int r = 0; r < WarSession.Regions; r++)
            {
                if (WarSession.Owner[r] != GameSession.MyTeam || WarSession.IsBase(r)) continue;
                var s = WarSession.State[r];
                if (s.Attackers > 0 && s.Progress > 0 && Time.time - _lastAttackNotice[r] > 10f)
                {
                    _lastAttackNotice[r] = Time.time;
                    AddNotice($"{WarSession.Label(r)} 공격받는 중", new Color(1f, 0.75f, 0.35f));
                }
                if ((s.Flags & WarSession.FlagIsolated) != 0 && s.IsolateFlipMs > 0 && _isoNoticed[r] != s.IsolateFlipMs)
                {
                    _isoNoticed[r] = s.IsolateFlipMs;
                    int sec = Mathf.Max(0, Mathf.CeilToInt((float)((s.IsolateFlipMs - now) / 1000.0)));
                    AddNotice($"{WarSession.Label(r)} 고립! {sec / 60}:{sec % 60:00} 안에 다시 연결하세요", new Color(1f, 0.45f, 0.4f));
                }
            }
        }

        ////////////////////////////////////////////////////////////////
        // 바닥 오버레이 (10x10 텍스처 1장)
        ////////////////////////////////////////////////////////////////
        void BuildOverlay()
        {
            _overlayTex = new Texture2D(WarSession.RC, WarSession.RC, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            _overlay = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _overlay.name = "TerritoryOverlay";
            Destroy(_overlay.GetComponent<Collider>());
            var rend = _overlay.GetComponent<Renderer>();
            rend.sharedMaterial = _fx;
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            rend.receiveShadows = false;
            float size = WarSession.RC * WarSession.RegionSize;
            _overlay.transform.SetParent(transform, false);
            _overlay.transform.position = new Vector3(size * 0.5f, 0.03f, size * 0.5f);
            _overlay.transform.rotation = Quaternion.Euler(90f, 0f, 0f);     // 쿼드 +Y 위 → UV (0,0) = 월드 (0,0)
            _overlay.transform.localScale = new Vector3(size, size, 1f);
            var mpb = new MaterialPropertyBlock();
            mpb.SetTexture(BaseMapId, _overlayTex);
            mpb.SetTexture(MainTexId, _overlayTex);
            mpb.SetColor(BaseColorId, Color.white);
            mpb.SetColor(ColorId, Color.white);
            rend.SetPropertyBlock(mpb);
        }

        void PaintOverlay()
        {
            if (_overlayTex == null) return;
            var px = new Color[WarSession.Regions];
            for (int r = 0; r < WarSession.Regions; r++)
            {
                var c = GameSession.TeamColor(WarSession.Owner[r]);
                c.a = WarSession.IsBase(r) ? 0.2f : 0.12f;
                px[r] = c;      // 텍스처 (x, y) = (cx, cy) → 인덱스 cy*10+cx
            }
            _overlayTex.SetPixels(px);
            _overlayTex.Apply(false, false);
        }

        ////////////////////////////////////////////////////////////////
        // 전선 빛 띠
        ////////////////////////////////////////////////////////////////
        void RebuildStrips()
        {
            foreach (var s in _strips) if (s != null) Destroy(s);
            _strips.Clear();
            float S = WarSession.RegionSize;
            const float h = 1.5f, t = 0.25f;
            for (int r = 0; r < WarSession.Regions; r++)
            {
                int cx = WarSession.RegionX(r), cy = WarSession.RegionY(r);
                // 오른쪽 변
                if (cx + 1 < WarSession.RC && WarSession.Owner[r] != WarSession.Owner[r + 1])
                {
                    float x = (cx + 1) * S, zc = (cy + 0.5f) * S;
                    Strip(new Vector3(x - t * 0.5f, h * 0.5f, zc), new Vector3(t, h, S), WarSession.Owner[r]);
                    Strip(new Vector3(x + t * 0.5f, h * 0.5f, zc), new Vector3(t, h, S), WarSession.Owner[r + 1]);
                }
                // 위쪽 변
                if (cy + 1 < WarSession.RC && WarSession.Owner[r] != WarSession.Owner[r + WarSession.RC])
                {
                    float z = (cy + 1) * S, xc = (cx + 0.5f) * S;
                    Strip(new Vector3(xc, h * 0.5f, z - t * 0.5f), new Vector3(S, h, t), WarSession.Owner[r]);
                    Strip(new Vector3(xc, h * 0.5f, z + t * 0.5f), new Vector3(S, h, t), WarSession.Owner[r + WarSession.RC]);
                }
            }
        }

        void Strip(Vector3 pos, Vector3 scale, byte team)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "Frontline";
            Destroy(go.GetComponent<Collider>());
            var rend = go.GetComponent<Renderer>();
            rend.sharedMaterial = _fx;
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            rend.receiveShadows = false;
            go.transform.SetParent(transform, false);
            go.transform.position = pos;
            go.transform.localScale = scale;
            var c = GameSession.TeamColor(team);
            c.a = 0.35f;
            _mpb.Clear();
            _mpb.SetColor(BaseColorId, c);
            _mpb.SetColor(ColorId, c);
            rend.SetPropertyBlock(_mpb);
            _strips.Add(go);
        }

        ////////////////////////////////////////////////////////////////
        // 깃발
        ////////////////////////////////////////////////////////////////
        void BuildFlags()
        {
            foreach (var f in _flags) if (f.Root != null) Destroy(f.Root.gameObject);
            _flags.Clear();
            _flagCountBuilt = WarSession.Flags.Count;
            foreach (var p in WarSession.Flags)
            {
                var root = new GameObject($"Flag_{p.Region}").transform;
                root.SetParent(transform, false);
                root.position = new Vector3(p.Pos.x, 0, p.Pos.y);
                var v = new FlagView { Region = p.Region, Root = root };
                Part(root, PrimitiveType.Cylinder, new Vector3(0, 2f, 0), new Vector3(0.12f, 2f, 0.12f), new Color(0.85f, 0.85f, 0.85f), RuntimeMaterials.Lit, out _);
                v.Banner = Part(root, PrimitiveType.Cube, new Vector3(0.65f, 3.55f, 0), new Vector3(1.2f, 0.75f, 0.06f), Color.white, RuntimeMaterials.Lit, out v.BannerR);
                float d = GameSession.CaptureRange * 2f;
                v.Disc = Part(root, PrimitiveType.Cylinder, new Vector3(0, 0.04f, 0), new Vector3(d, 0.01f, d), Color.white, _fx, out v.DiscR);
                v.Gauge = Part(root, PrimitiveType.Cylinder, new Vector3(0, 0.05f, 0), new Vector3(0.01f, 0.01f, 0.01f), Color.white, _fx, out v.GaugeR);
                _flags.Add(v);
            }
        }

        static Transform Part(Transform parent, PrimitiveType type, Vector3 pos, Vector3 scale, Color c, Material mat, out Renderer rend)
        {
            var go = GameObject.CreatePrimitive(type);
            Destroy(go.GetComponent<Collider>());
            rend = go.GetComponent<Renderer>();
            rend.sharedMaterial = mat;
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            var mpb = new MaterialPropertyBlock();
            mpb.SetColor(BaseColorId, c);
            mpb.SetColor(ColorId, c);
            rend.SetPropertyBlock(mpb);
            return go.transform;
        }

        void SetColor(Renderer r, Color c)
        {
            _mpb.Clear();
            _mpb.SetColor(BaseColorId, c);
            _mpb.SetColor(ColorId, c);
            r.SetPropertyBlock(_mpb);
        }

        void UpdateFlags()
        {
            foreach (var v in _flags)
            {
                byte owner = WarSession.Owner[v.Region];
                var oc = GameSession.TeamColor(owner);
                SetColor(v.BannerR, oc);
                // 깃발 흔들림
                v.Banner.localRotation = Quaternion.Euler(0, Mathf.Sin(Time.time * 2f + v.Region) * 12f, 0);
                bool contested = WarSession.Contested(v.Region);
                var dc = oc; dc.a = contested ? 0.22f + 0.1f * Mathf.Sin(Time.time * 4f) : 0.12f;
                SetColor(v.DiscR, dc);
                var s = WarSession.State[v.Region];
                float k = s.Progress / 100f;
                float d = GameSession.CaptureRange * 2f * Mathf.Sqrt(k);
                v.Gauge.localScale = new Vector3(Mathf.Max(0.01f, d), 0.01f, Mathf.Max(0.01f, d));
                var gc = GameSession.TeamColor(owner == GameSession.TeamL ? GameSession.TeamR : GameSession.TeamL);
                gc.a = 0.55f;
                SetColor(v.GaugeR, gc);
            }
        }

        ////////////////////////////////////////////////////////////////
        // HUD용 조회
        ////////////////////////////////////////////////////////////////
        /// <summary>내 진영이 점령할 수 있는 가장 가까운 깃발 (없으면 false)</summary>
        public static bool NearestAttackFlag(Vector2 me, out WarSession.WarPoint flag)
        {
            flag = default;
            float best = float.MaxValue;
            bool found = false;
            foreach (var f in WarSession.Flags)
            {
                if (!WarSession.CapturableBy(GameSession.MyTeam, f.Region)) continue;
                float d = (f.Pos - me).sqrMagnitude;
                if (d < best) { best = d; flag = f; found = true; }
            }
            return found;
        }

        /// <summary>공격받는 내 구역의 깃발들</summary>
        public static IEnumerable<WarSession.WarPoint> AttackedOwnFlags()
        {
            foreach (var f in WarSession.Flags)
            {
                var s = WarSession.State[f.Region];
                if (WarSession.Owner[f.Region] == GameSession.MyTeam && s.Attackers > 0 && s.Progress > 0) yield return f;
            }
        }

        /// <summary>범위 안 가장 가까운 깃발 (F 대상 후보, 18.3). 점령 가능하거나 내 구역(수비)인 것만</summary>
        public static bool FlagInRange(Vector2 me, out WarSession.WarPoint flag, out float dist)
        {
            flag = default;
            dist = float.MaxValue;
            bool found = false;
            foreach (var f in WarSession.Flags)
            {
                float d = (f.Pos - me).magnitude;
                if (d > GameSession.CaptureRange || d >= dist) continue;
                bool own = WarSession.Owner[f.Region] == GameSession.MyTeam;
                if (!own && !WarSession.CapturableBy(GameSession.MyTeam, f.Region)) continue;
                flag = f; dist = d; found = true;
            }
            return found;
        }
    }
}
