using System.Collections.Generic;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 아이템 아이콘 (Tools/icons/build_icons.py가 만든 아틀라스 Resources/Icons/item_icons + 칸 표 item_icons_map).
    /// 머티리얼 하나(M_ItemIcon, URP Unlit 반투명)를 같이 쓰고, 아이템마다 UV만 다른 사각형 메시를 쓴다.
    /// </summary>
    public static class ItemIcons
    {
        static Dictionary<byte, Rect> s_uv;
        static readonly Dictionary<byte, Mesh> s_mesh = new Dictionary<byte, Mesh>();
        static Material s_mat;

        public static void ResetStatics()
        {
            s_uv = null;
            s_mesh.Clear();
            s_mat = null;
        }

        static void Load()
        {
            if (s_uv != null) return;
            s_uv = new Dictionary<byte, Rect>();
            s_mat = Resources.Load<Material>("Materials/M_ItemIcon");
            var ta = Resources.Load<TextAsset>("Icons/item_icons_map");
            if (ta == null || s_mat == null) { Debug.LogWarning("[ItemIcons] Resources/Icons 또는 M_ItemIcon 없음 → 상자 모양으로 표시"); return; }
            float size = 0f, cell = 0f;
            int cols = 1;
            foreach (var raw in ta.text.Split('\n'))
            {
                var t = raw.Trim().Split(' ');
                if (t[0] == "grid" && t.Length >= 4) { size = int.Parse(t[1]); cell = int.Parse(t[2]); cols = int.Parse(t[3]); continue; }
                if (size <= 0f || t.Length < 2 || !byte.TryParse(t[0], out var id) || !int.TryParse(t[1], out var n)) continue;
                s_uv[id] = new Rect(n % cols * cell / size, 1f - (n / cols + 1) * cell / size, cell / size, cell / size);
            }
        }

        /// <summary>아틀라스 안 자리 (GUI.DrawTextureWithTexCoords에도 그대로 쓸 수 있다)</summary>
        public static bool TryGetUv(byte id, out Rect uv)
        {
            Load();
            return s_uv.TryGetValue(id, out uv);
        }

        /// <summary>한 변 size(m)인 아이콘 사각형. 아이콘이 없는 아이템이면 null. 카메라를 보게 돌리는 것은 부르는 쪽이 한다</summary>
        public static Transform Create(byte id, Transform parent, Vector3 localPos, float size)
        {
            if (!TryGetUv(id, out var uv)) return null;
            if (!s_mesh.TryGetValue(id, out var m) || m == null)
            {
                m = new Mesh { name = "ItemIcon_" + id };
                m.vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f), new Vector3(0.5f, -0.5f, 0f) };
                m.uv = new[] { new Vector2(uv.xMin, uv.yMin), new Vector2(uv.xMin, uv.yMax), new Vector2(uv.xMax, uv.yMax), new Vector2(uv.xMax, uv.yMin) };
                m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                m.RecalculateBounds();
                s_mesh[id] = m;
            }
            var go = new GameObject("Icon");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = new Vector3(size, size, size);
            go.AddComponent<MeshFilter>().sharedMesh = m;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = s_mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return go.transform;
        }
    }
}
