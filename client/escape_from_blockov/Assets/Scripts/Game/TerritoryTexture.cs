using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v11 영토 그림 (game-spec 22.2): 월드를 칸으로 나눠 칸마다 가장 가까운 거점(보로노이)의 소유 색을 칠한 텍스처.
    /// 바닥 오버레이(TerritoryManager)와 전체 맵(GameHUD)이 같이 쓴다. 텍스처 (x, y) = 월드 (x, z) 방향 (아래 줄 = z 0)
    ///  - 소유가 다른 거점 사이 경계 = 전선 색, 같은 소유 거점 사이 경계 = 옅은 경계 색
    /// </summary>
    public sealed class TerritoryTexture
    {
        public readonly Texture2D Texture;
        public readonly int W, H;
        public readonly float Cell;
        readonly byte[] _grid;
        readonly byte[] _edge;       // 0 = 안쪽, 1 = 다른 거점과 맞닿음
        readonly int[] _n1, _n2;      // 맞닿은 이웃 칸 (오른쪽·위쪽 우선)
        readonly Color32[] _buf;

        public TerritoryTexture(float cell)
        {
            Cell = cell;
            _grid = WarSession.RegionGrid(cell, out W, out H);
            _edge = new byte[W * H];
            _n1 = new int[W * H];
            _n2 = new int[W * H];
            for (int z = 0; z < H; z++)
                for (int x = 0; x < W; x++)
                {
                    int i = z * W + x, r = _grid[i];
                    _n1[i] = _n2[i] = -1;
                    void Look(int xx, int zz)
                    {
                        if (xx < 0 || zz < 0 || xx >= W || zz >= H) return;
                        int j = zz * W + xx;
                        if (_grid[j] == r) return;
                        _edge[i] = 1;
                        if (_n1[i] < 0) _n1[i] = j; else if (_n2[i] < 0 && _grid[j] != _grid[_n1[i]]) _n2[i] = j;
                    }
                    Look(x + 1, z); Look(x - 1, z); Look(x, z + 1); Look(x, z - 1);
                }
            _buf = new Color32[W * H];
            Texture = new Texture2D(W, H, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "Territory" };
        }

        public int RegionAt(int x, int z) => _grid[z * W + x];

        /// <summary>거점별 채움 색으로 다시 칠한다. front = 소유가 다른 경계, border = 같은 소유 경계 (a = 0이면 채움색)</summary>
        public void Paint(Color[] fill, Color front, Color border)
        {
            var f32 = new Color32[fill.Length];
            for (int k = 0; k < fill.Length; k++) f32[k] = fill[k];
            Color32 fr = front, bo = border;
            var own = WarSession.Owner;
            for (int i = 0; i < _buf.Length; i++)
            {
                int r = _grid[i];
                if (_edge[i] == 0) { _buf[i] = f32[r]; continue; }
                bool diff = (_n1[i] >= 0 && own[_grid[_n1[i]]] != own[r]) || (_n2[i] >= 0 && own[_grid[_n2[i]]] != own[r]);
                var c = diff ? fr : bo;
                _buf[i] = c.a == 0 ? f32[r] : c;
            }
            Texture.SetPixels32(_buf);
            Texture.Apply(false, false);
        }

        public void Destroy()
        {
            if (Texture != null) Object.Destroy(Texture);
        }
    }
}
