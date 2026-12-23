using System.Collections.Generic;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 팡팡식 벽 반투명: 쿼터뷰에서 카메라가 따라가는 캐릭터를 가리는 벽·오브젝트·엄폐물에 디더 구멍을 낸다.
    /// 맵(MapV11)의 URP Lit 머티리얼을 같은 값의 Blockov/OccluderLit(Lit 복사본 + 구멍, Resources/Shaders)로 바꿔 끼우고,
    /// 매 프레임 전역 값(_OccPlayerWS·_OccRadius)을 넣는다. 바닥(Ground_*)·물은 바꾸지 않는다. 숄더뷰에서는 끈다.
    /// </summary>
    public sealed class OccluderFade : MonoBehaviour
    {
        const string ShaderPath = "Shaders/BlockovOccluderLit";
        const string LitName = "Universal Render Pipeline/Lit";
        public const string MapRootName = "MapV11";
        /// <summary>구멍 반지름 (m, 캐릭터 깊이 기준)</summary>
        public float Radius = 2.6f;
        /// <summary>켜고 끌 때 걸리는 시간 (초)</summary>
        public float FadeSeconds = 0.2f;

        static readonly int PlayerId = Shader.PropertyToID("_OccPlayerWS");
        static readonly int RadiusId = Shader.PropertyToID("_OccRadius");
        static Shader _shader;
        static bool _shaderTried;
        static readonly Dictionary<Material, Material> Cache = new Dictionary<Material, Material>();

        internal static void ResetStatics()
        {
            Cache.Clear();
            _shaderTried = false;
            _shader = null;
            Shader.SetGlobalVector(PlayerId, Vector4.zero);
        }

        CameraRig _rig;
        float _strength;

        /// <summary>URP Lit 불투명 머티리얼이면 구멍 버전(캐시)을, 아니면 그대로 돌려준다</summary>
        public static Material Convert(Material src)
        {
            if (src == null || src.shader == null || src.shader.name != LitName) return src;
            if (src.HasProperty("_Surface") && src.GetFloat("_Surface") > 0.5f) return src;     // 반투명은 그대로
            if (Cache.TryGetValue(src, out var m) && m != null) return m;
            if (!_shaderTried)
            {
                _shaderTried = true;
                _shader = Resources.Load<Shader>(ShaderPath);
                if (_shader == null || !_shader.isSupported) { Debug.LogWarning($"[OccluderFade] Resources/{ShaderPath} 셰이더를 쓸 수 없음 → 벽 반투명 끔"); _shader = null; }
            }
            if (_shader == null) return src;
            m = new Material(src) { name = src.name + " (Occ)" };
            int queue = src.renderQueue;
            m.shader = _shader;
            m.renderQueue = queue;
            Cache[src] = m;
            return m;
        }

        /// <summary>렌더러의 머티리얼을 모두 바꿔 끼운다</summary>
        public static void Apply(Renderer r)
        {
            if (r == null) return;
            var mats = r.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < mats.Length; i++)
            {
                var c = Convert(mats[i]);
                if (c != mats[i]) { mats[i] = c; changed = true; }
            }
            if (changed) r.sharedMaterials = mats;
        }

        public void Init(CameraRig rig) => _rig = rig;

        void Start()
        {
            var root = GameObject.Find(MapRootName);
            int n = 0;
            if (root != null)
            {
                foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
                {
                    string nm = r.gameObject.name;
                    if (nm.StartsWith("Ground_") || nm == "Water" || nm == "IceEdge") continue;
                    Apply(r);
                    n++;
                }
            }
            Debug.Log($"[OccluderFade] 맵 렌더러 {n}개에 벽 반투명 적용");
        }

        void LateUpdate()
        {
            var target = _rig != null ? _rig.Target : null;
            bool on = target != null && target.gameObject.activeInHierarchy && !CameraRig.Shoulder;
            float step = FadeSeconds > 0f ? Time.deltaTime / FadeSeconds : 1f;
            _strength = Mathf.MoveTowards(_strength, on ? 1f : 0f, step);
            Vector3 p = target != null ? target.position + Vector3.up * 1.0f : Vector3.zero;
            Shader.SetGlobalVector(PlayerId, new Vector4(p.x, p.y, p.z, _strength));
            Shader.SetGlobalFloat(RadiusId, Radius);
        }

        void OnDestroy()
        {
            Shader.SetGlobalVector(PlayerId, Vector4.zero);
            foreach (var kv in Cache) if (kv.Value != null) Destroy(kv.Value);
            Cache.Clear();
        }
    }
}
