using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 시야(안개) (game-spec 20.10, v11 결정 2026-11-19, 클라 전용).
    ///  - 보이는 곳 = 내 주변 20m 원(360°) + 조준 방향 앞 150° · 100m. 벽·멀쩡한 파괴 가능 엄폐물이 가린다(총알 판정과 같은 칸, 낮은 엄폐물은 안 가림)
    ///  - 보이지 않는 곳은 어둡게 덮는다: 벽 높이 위(2.6m)에 깐 반투명 고리 메시. 정사영 사선 카메라라서 높이만큼 z를 당겨 바닥과 맞춘다
    ///  - 시야 밖 캐릭터(적·아군)는 숨긴다. 파티원은 항상 보이고 파티원 주변 20m도 보인다(시야 공유). 총구 화염·발소리는 시야 밖에서도
    ///  - 관전 중에는 관전 대상의 시야
    /// </summary>
    public sealed class FogOfWar : MonoBehaviour
    {
        public const float CircleRadius = 20f, ConeDeg = 150f, Far = 100f;
        const float OverlayHeight = 2.6f, OverlayFar = 140f, WallFaceExtra = 1.8f;
        const int Rays = 240;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");

        public static FogOfWar Instance { get; private set; }
        public static bool Enabled = true;

        // v10.1: 경계를 부드럽게 — 같은 고리를 안쪽 경계만 조금씩 밀어 여러 겹 겹친다 (겹칠수록 진해짐 = 안개처럼 번짐)
        const int Layers = 5;
        const float LayerStep = 0.9f, LayerAlpha = 0.18f;
        GameController _gc;
        Mesh[] _meshes = new Mesh[Layers];
        MeshRenderer[] _mrs = new MeshRenderer[Layers];
        float[] _dist = new float[Rays];
        Vector3[] _verts;
        int[] _tris;
        Vector2 _eye;
        float _aim;
        uint _eyeId;

        void Awake() => Instance = this;
        void OnDestroy() { if (Instance == this) Instance = null; foreach (var m in _meshes) if (m != null) Destroy(m); }

        void Start()
        {
            _gc = GetComponent<GameController>();
            var mat = Resources.Load<Material>("Materials/M_FxTransparent");
            var mpb = new MaterialPropertyBlock();
            var c = new Color(0.01f, 0.02f, 0.05f, LayerAlpha);
            mpb.SetColor(BaseColorId, c); mpb.SetColor(ColorId, c);
            for (int k = 0; k < Layers; k++)
            {
                var go = new GameObject("FogOverlay" + k);
                var mf = go.AddComponent<MeshFilter>();
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat != null ? mat : RuntimeMaterials.Lit;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.SetPropertyBlock(mpb);
                _meshes[k] = new Mesh { name = "Fog" + k };
                _meshes[k].MarkDynamic();
                mf.sharedMesh = _meshes[k];
                _mrs[k] = mr;
            }
            _verts = new Vector3[Rays * 2];
            _tris = new int[Rays * 6];
            for (int i = 0; i < Rays; i++)
            {
                int a = i * 2, b = ((i + 1) % Rays) * 2, k = i * 6;
                _tris[k] = a; _tris[k + 1] = a + 1; _tris[k + 2] = b;
                _tris[k + 3] = b; _tris[k + 4] = a + 1; _tris[k + 5] = b + 1;
            }
        }

        // 시야의 주인: 살아 있으면 나, 관전 중이면 관전 대상
        CharacterView Viewer()
        {
            if (_gc == null) return null;
            if (_gc.LocalDead && _gc.SpectateTarget != 0 && _gc.Remotes.TryGetValue(_gc.SpectateTarget, out var rc) && rc != null) return rc;
            return _gc.LocalView;
        }

        void LateUpdate()
        {
            var v = Viewer();
            if (v == null || _meshes[0] == null) return;
            _eye = v.PosXZ;
            _aim = v.AimAngle;
            _eyeId = v.PlayerId;
            foreach (var mr in _mrs) mr.enabled = Enabled;

            var cam = _gc.Rig != null ? _gc.Rig.GetComponent<Camera>() : Camera.main;
            float pitch = cam != null ? cam.transform.eulerAngles.x : 55f;
            float zShift = OverlayHeight / Mathf.Tan(Mathf.Max(10f, pitch) * Mathf.Deg2Rad);
            float half = ConeDeg * 0.5f;
            for (int i = 0; i < Rays; i++)
            {
                float a = i * 360f / Rays;
                var dir = new Vector2(Mathf.Cos(a * Mathf.Deg2Rad), Mathf.Sin(a * Mathf.Deg2Rad));
                bool cone = Mathf.Abs(Mathf.DeltaAngle(a, _aim)) <= half;
                float maxd = cone ? Far : CircleRadius;
                float t = ObstacleMap.RaycastBullet(_eye, _eye + dir * maxd);
                _dist[i] = t <= 1f ? Mathf.Min(maxd, t * maxd + WallFaceExtra) : maxd;   // v11: 앞쪽도 100m까지만
            }
            for (int k = 0; k < Layers; k++)
            {
                float push = (k - (Layers - 1) * 0.5f) * LayerStep;      // 경계 앞뒤로 고르게
                for (int i = 0; i < Rays; i++)
                {
                    float a = i * 360f / Rays * Mathf.Deg2Rad;
                    var dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                    float d = _dist[i] >= OverlayFar ? OverlayFar : Mathf.Clamp(_dist[i] + push, 0.5f, OverlayFar);
                    var inner = _eye + dir * d;
                    var outer = _eye + dir * OverlayFar;
                    _verts[i * 2] = new Vector3(inner.x, OverlayHeight, inner.y - zShift);
                    _verts[i * 2 + 1] = new Vector3(outer.x, OverlayHeight, outer.y - zShift);
                }
                var mesh = _meshes[k];
                mesh.vertices = _verts;
                if (mesh.triangles.Length != _tris.Length) mesh.triangles = _tris;
                mesh.RecalculateBounds();
            }

            // 캐릭터 숨기기
            foreach (var rc in _gc.RemoteCharacters)
                if (rc != null) rc.SetFogVisible(!Enabled || rc.IsPartyMember || rc.PlayerId == _eyeId || IsVisible(rc.PosXZ));
        }

        static bool InView(Vector2 eye, float aim, Vector2 p, bool cone)
        {
            var d = p - eye;
            float dist = d.magnitude;
            if (dist < 0.5f) return true;
            if (dist > Far) return false;
            bool inCircle = dist <= CircleRadius + 0.5f;
            if (!inCircle && !(cone && Mathf.Abs(Mathf.DeltaAngle(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg, aim)) <= ConeDeg * 0.5f)) return false;
            // v10.1: 몸 중심만 보면 벽 모서리에 걸린 적이 안 보인다 → 중심 + 몸 양옆(±0.45m) 중 하나라도 보이면 보임
            if (ObstacleMap.RaycastBullet(eye, p) > 1f) return true;
            var side = new Vector2(-d.y, d.x) / dist * 0.45f;
            return ObstacleMap.RaycastBullet(eye, p + side) > 1f || ObstacleMap.RaycastBullet(eye, p - side) > 1f;
        }

        /// <summary>월드 위치가 지금 보이는가 (내 시야 + 파티원 주변 20m)</summary>
        public bool IsVisible(Vector2 p)
        {
            if (!Enabled) return true;
            if (InView(_eye, _aim, p, true)) return true;
            if (_gc == null || _gc.Party == null) return false;
            foreach (var rc in _gc.RemoteCharacters)
                if (rc != null && rc.IsPartyMember && !rc.IsDying && (rc.PosXZ - p).sqrMagnitude <= (CircleRadius + 0.5f) * (CircleRadius + 0.5f) && InView(rc.PosXZ, rc.AimAngle, p, false))
                    return true;
            return false;
        }

        public static bool Visible(Vector2 p) => Instance == null || Instance.IsVisible(p);
    }
}
