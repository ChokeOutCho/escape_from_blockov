using System;
using System.Collections.Generic;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v11 맵 에셋 대응표: 맵 오브젝트 종류(type, map/v11/out/objects.json) → 프리팹.
    ///  - 에셋을 새로 만들면 여기서 해당 type의 프리팹 칸만 바꾼다(맵 데이터·코드는 그대로).
    ///  - 프리팹은 기준 크기(refSize, w = 로컬 X · d = 로컬 Z)로, 피벗은 바닥 중앙에 만든다.
    ///    임포터(MapV11Builder)가 fit 규칙으로 실제 크기에 맞춘다.
    ///  - 프리팹을 여러 개 넣으면 오브젝트의 variant 값으로 골라 쓴다(다시 만들어도 같은 자리에 같은 모양).
    /// </summary>
    [CreateAssetMenu(menuName = "Blockov/Map Asset Catalog", fileName = "MapAssetCatalog")]
    public sealed class MapAssetCatalog : ScriptableObject
    {
        public enum Fit
        {
            None,       // 크기 그대로
            Uniform,    // w / refSize.x 비율로 X·Y·Z 균등 (나무·바위)
            XZ,         // X = w / refSize.x, Z = d / refSize.y, 높이는 그대로 (건물·담·컨테이너)
        }

        [Serializable]
        public sealed class Entry
        {
            public string type;
            [Tooltip("이 종류로 쓸 프리팹들. 여러 개면 variant로 골라 씀")]
            public GameObject[] prefabs = Array.Empty<GameObject>();
            [Tooltip("프리팹을 만든 기준 크기 (x = w 로컬 X, y = d 로컬 Z), m")]
            public Vector2 refSize = new Vector2(4f, 4f);
            [Tooltip("참고용 높이 (m). 임시 프리팹 생성에만 쓴다")]
            public float height = 2f;
            public Fit fit = Fit.XZ;
            [Tooltip("켜면 height.png의 고지 높이에 올려 놓는다. 계단·경사로·다리는 끔(지면 기준으로 만든 모델)")]
            public bool sampleHeight = true;
            [TextArea] public string note;
        }

        [Serializable]
        public sealed class GroundEntry
        {
            public string name;         // ground.png 값 순서와 같은 이름 (sea, sand, grass ...)
            public Material material;
        }

        public List<Entry> entries = new List<Entry>();
        public List<GroundEntry> ground = new List<GroundEntry>();
        public Material water;
        public Material cliff;
        [Tooltip("해안 바위 절벽 높이 (고지 절벽은 맵의 plateau_height)")]
        public float coastCliffHeight = 7f;     // 2026-12-11: 못 올라가는 벽은 7m 이상 (빌더도 ObstacleMap.BlockingWallMinHeight 아래로는 쓰지 않음)

        Dictionary<string, Entry> _byType;

        void OnValidate() => _byType = null;
        /// <summary>코드로 entries를 고친 뒤 부른다 (찾기 표를 다시 만들게)</summary>
        public void ResetCache() => _byType = null;

        public Entry Find(string type)
        {
            if (_byType == null)
            {
                _byType = new Dictionary<string, Entry>();
                foreach (var e in entries)
                    if (e != null && !string.IsNullOrEmpty(e.type)) _byType[e.type] = e;
            }
            return type != null && _byType.TryGetValue(type, out var r) ? r : null;
        }

        /// <summary>variant로 프리팹 하나 고르기 (빈 칸은 건너뜀)</summary>
        public static GameObject Pick(Entry e, int variant)
        {
            if (e == null || e.prefabs == null || e.prefabs.Length == 0) return null;
            int n = e.prefabs.Length, start = (int)((uint)variant % (uint)n);
            for (int k = 0; k < n; k++)
            {
                var p = e.prefabs[(start + k) % n];
                if (p != null) return p;
            }
            return null;
        }

        public Material GroundMaterial(string name)
        {
            foreach (var g in ground)
                if (g != null && g.name == name) return g.material;
            return null;
        }
    }
}
