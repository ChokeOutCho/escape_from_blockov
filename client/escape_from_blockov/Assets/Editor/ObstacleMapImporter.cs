using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Blockov.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Blockov.EditorTools
{
    /// <summary>
    /// 엄폐물 맵 도구 (메뉴: Blockov/Map/...)
    ///  1) BMP(1픽셀 = 1m, 검정 = 벽, 회색 = 낮은 엄폐물, 빨강 = 파괴 가능 엄폐물, 흰색 = 빈 곳)를 읽어
    ///  2) 같은 셀 값의 인접 픽셀을 사각형으로 병합 + 파괴 가능 엄폐물 번호 매기기 → Resources/Map/obstacle_map.bytes (런타임 충돌·미니맵·엄폐물용)
    ///  3) 벽·낮은 엄폐물은 256m 청크 단위 메시를 만들어 Assets/Map/Generated/ObstacleChunks.asset에 저장
    ///  4) TestArena 씬의 "Obstacles" 오브젝트를 새로 구성하고, "Covers"(CoverManager: 실행 시 파괴 가능 엄폐물 상자 생성)를 두고 저장
    /// 서버는 같은 BMP를 직접 읽는다(GameServer/ObstacleMap.cpp). 판정 규칙·해시·엄폐물 번호는 서버와 동일해야 한다 (game-spec 3.3).
    /// </summary>
    public sealed class ObstacleMapImporter : EditorWindow
    {
        const int SizeX = ObstacleMap.SizeX, SizeZ = ObstacleMap.SizeZ;
        const string ArenaScene = "Assets/Scenes/TestArena.unity";
        const string BytesPath = "Assets/Resources/Map/obstacle_map.bytes";
        const string FloorBytesPath = "Assets/Resources/Map/floor_map.bytes";     // v13 바닥 높이 (game-spec 24장) = BMP 옆 floor.raw 복사
        const string MeshAssetPath = "Assets/Map/Generated/ObstacleChunks.asset";
        const string WallMatPath = "Assets/Materials/Arena/M_Obstacle_Wall.mat";
        const string LowMatPath = "Assets/Materials/Arena/M_Obstacle_Low.mat";
        const string PrefBmp = "Blockov.ObstacleBmpPath";

        string _bmpPath;
        float _wallHeight = 2.5f;
        float _lowHeight = 1.1f;
        int _chunkSize = 256;

        [MenuItem("Blockov/Map/Obstacle Map Importer...", priority = 1)]
        static void Open() => GetWindow<ObstacleMapImporter>("Obstacle Map");

        public static string DefaultBmpPath =>
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "..", "map", "antarctic", "out", "obstacles.bmp"));     // v18 남극 맵 (bake_antarctic.py 결과물)

        void OnEnable()
        {
            _bmpPath = EditorPrefs.GetString(PrefBmp, DefaultBmpPath);
        }

        void OnGUI()
        {
            EditorGUILayout.HelpBox(
                "BMP 규칙: 1픽셀 = 1m×1m, 이미지 좌하단 = 월드 (0,0), 위쪽 = 북쪽(+Z)\n" +
                "빨강(R≥150, G·B≤100) = 파괴 가능 엄폐물: 체력 = 10 × (1 + (R−150)×9/105), 같은 색으로 이어진 칸 = 1개\n" +
                "검정(밝기<64) = 벽: 이동·총알 차단\n회색(64~223) = 낮은 엄폐물: 이동만 차단\n흰색(≥224) = 빈 곳\n" +
                "그림판에서 '24비트 비트맵'으로 저장하세요(16색으로 저장하면 빨강 단계가 사라짐). 서버도 같은 파일을 읽습니다.",
                MessageType.Info);
            EditorGUILayout.BeginHorizontal();
            _bmpPath = EditorGUILayout.TextField("BMP 파일", _bmpPath);
            if (GUILayout.Button("...", GUILayout.Width(30)))
            {
                var p = EditorUtility.OpenFilePanel("장애물 BMP", Path.GetDirectoryName(_bmpPath), "bmp");
                if (!string.IsNullOrEmpty(p)) _bmpPath = p;
            }
            EditorGUILayout.EndHorizontal();
            _wallHeight = EditorGUILayout.FloatField("벽 높이 (m)", _wallHeight);
            _lowHeight = EditorGUILayout.FloatField("낮은 엄폐물 높이 (m)", _lowHeight);
            _chunkSize = EditorGUILayout.IntPopup("청크 크기 (m)", _chunkSize, new[] { "128", "256", "512" }, new[] { 128, 256, 512 });

            EditorGUILayout.Space();
            if (GUILayout.Button("BMP 가져오기 → 씬 엄폐물 갱신", GUILayout.Height(32)))
            {
                EditorPrefs.SetString(PrefBmp, _bmpPath);
                Debug.Log(Import(_bmpPath, _wallHeight, _lowHeight, _chunkSize));
            }
        }

        /// <summary>v11: 항상 기본 BMP(map/antarctic/out/obstacles.bmp). 창에서 고른 다른 BMP는 창의 버튼으로만</summary>
        [MenuItem("Blockov/Map/Import Obstacles (default BMP)", priority = 2)]
        public static void ImportDefault()
        {
            Debug.Log(Import(DefaultBmpPath, 2.5f, 1.1f, 256));
        }


        ////////////////////////////////////////////////////////////////////
        // 가져오기
        ////////////////////////////////////////////////////////////////////
        public static string Import(string bmpPath, float wallHeight, float lowHeight, int chunkSize)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            byte[] cells = ReadBmp(bmpPath, out int imgW, out int imgH, out byte[] terrain);
            uint hash = Fnv1a(cells);
            // v8: 깃발(4)·부활 거점(8) 칸은 해시에만 쓰고 빈 칸으로 (위치는 서버가 SC_WAR_POINTS로 보낸다, game-spec 18.7)
            int flagCells = 0, spawnCells = 0;
            for (long i = 0; i < cells.LongLength; i++)
            {
                if (cells[i] == CellFlag) { cells[i] = ObstacleMap.Empty; flagCells++; }
                else if (cells[i] == CellSpawn) { cells[i] = ObstacleMap.Empty; spawnCells++; }
            }
            var coverOf = BuildCovers(cells, out var coverHp);
            var rects = MergeRects(cells, coverOf);
            long wallCells = 0, lowCells = 0, destCells = 0;
            foreach (var c in cells) { if (c == ObstacleMap.Wall) wallCells++; else if (c == ObstacleMap.Low) lowCells++; else if ((c & 3) == ObstacleMap.Dest) destCells++; }
            // v0.20 지형 (game-spec 21장): 메시용 셀 = 벽·낮은 엄폐물 + 언덕·강·다리·강가 (파괴 가능 엄폐물은 CoverManager가 만든다)
            var vis = BuildVisualCells(cells, terrain, out long hillCells, out long riverCells, out long bridgeCells);
            var visRects = MergeRaw(vis);
            var terrainRects = MergeRaw(terrain);       // 런타임 미니맵용 (종류 = TerrainOf)
            var rails = BuildBridgeRails(terrain);

            // 1) 런타임 데이터
            Directory.CreateDirectory(Path.GetDirectoryName(BytesPath));
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(Encoding.ASCII.GetBytes("BKOM"));
                bw.Write((ushort)ObstacleMap.FileVersion);
                bw.Write((ushort)SizeX);
                bw.Write((ushort)SizeZ);
                bw.Write(hash);
                bw.Write(rects.Count);
                foreach (var r in rects)
                {
                    bw.Write(r.Type); bw.Write((ushort)r.X); bw.Write((ushort)r.Z); bw.Write((ushort)r.W); bw.Write((ushort)r.H); bw.Write(r.Cover);
                }
                bw.Write(coverHp.Count);
                foreach (var hp in coverHp) bw.Write(hp);
                bw.Write(terrainRects.Count);       // v4: 지형 사각형 (미니맵)
                foreach (var r in terrainRects)
                {
                    bw.Write(r.Type); bw.Write((ushort)r.X); bw.Write((ushort)r.Z); bw.Write((ushort)r.W); bw.Write((ushort)r.H);
                }
                File.WriteAllBytes(BytesPath, ms.ToArray());
            }
            AssetDatabase.ImportAsset(BytesPath);

            // 1-1) v13 바닥 높이: BMP와 같은 폴더의 floor.raw (bake_antarctic.py가 굽는다)를 그대로 복사
            string floorSrc = Path.Combine(Path.GetDirectoryName(bmpPath) ?? "", "floor.raw");
            string floorNote;
            if (File.Exists(floorSrc) && new FileInfo(floorSrc).Length == (long)SizeX * SizeZ)
            {
                File.Copy(floorSrc, FloorBytesPath, true);
                AssetDatabase.ImportAsset(FloorBytesPath);
                floorNote = "floor.raw 복사";
            }
            else
            {
                floorNote = "floor.raw 없음 (올라설 수 있는 칸 없음) — map/antarctic에서 python bake_antarctic.py";
                Debug.LogWarning("[ObstacleMapImporter] " + floorSrc + ": " + floorNote);
            }

            // 2) 청크 메시
            var chunks = new Dictionary<Vector2Int, List<ObstacleMap.RectCell>>();
            var chunkRails = new Dictionary<Vector2Int, List<Rect>>();
            foreach (var r in visRects)
            {
                var key = new Vector2Int(r.X / chunkSize, r.Z / chunkSize);
                if (!chunks.TryGetValue(key, out var list)) chunks[key] = list = new List<ObstacleMap.RectCell>();
                list.Add(r);
            }
            foreach (var rr in rails)
            {
                var key = new Vector2Int((int)rr.x / chunkSize, (int)rr.y / chunkSize);
                if (!chunks.ContainsKey(key)) chunks[key] = new List<ObstacleMap.RectCell>();
                if (!chunkRails.TryGetValue(key, out var list)) chunkRails[key] = list = new List<Rect>();
                list.Add(rr);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(MeshAssetPath));
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(MeshAssetPath) != null)
                AssetDatabase.MoveAssetToTrash(MeshAssetPath);   // 이전 메시는 휴지통으로
            var container = ScriptableObject.CreateInstance<ObstacleChunkSet>();
            AssetDatabase.CreateAsset(container, MeshAssetPath);
            var meshes = new Dictionary<Vector2Int, Mesh>();
            foreach (var kv in chunks)
            {
                chunkRails.TryGetValue(kv.Key, out var railList);
                var mesh = BuildChunkMesh(kv.Value, railList, wallHeight, lowHeight);
                mesh.name = $"ObstacleChunk_{kv.Key.x}_{kv.Key.y}";
                AssetDatabase.AddObjectToAsset(mesh, container);
                meshes[kv.Key] = mesh;
            }
            AssetDatabase.SaveAssets();

            // 3) 씬
            var wallMat = GetOrCreateMaterial(WallMatPath, new Color(0.2f, 0.21f, 0.25f));
            var lowMat = GetOrCreateMaterial(LowMatPath, new Color(0.66f, 0.58f, 0.42f));
            var terrainMats = TerrainMaterials.GetOrCreate();      // 언덕 윗면·절벽·물·강가·다리 (노이즈 텍스처 합성)
            var scene = EnsureArenaOpen();
            // v11: 씬에 대응표 방식 맵(MapV11, MapV11Builder.ApplyToArena)이 있으면 셀 메시·바닥 판은 숨긴다 (판정 데이터는 그대로 씀)
            bool v11Visual = GameObject.Find(MapV11Builder.ArenaRootName) != null;
            var root = GameObject.Find("Obstacles");
            if (root != null) DestroyImmediate(root);
            root = new GameObject("Obstacles");
            var info = root.AddComponent<ObstacleMapInfo>();
            info.SourceBmp = bmpPath;
            info.Hash = $"0x{hash:X8}";
            info.RectCount = rects.Count;
            info.WallCells = wallCells;
            info.LowCells = lowCells;
            info.HillCells = hillCells;
            info.RiverCells = riverCells;
            info.BridgeCells = bridgeCells;
            info.ImportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            foreach (var kv in meshes)
            {
                var go = new GameObject(kv.Value.name);
                go.transform.SetParent(root.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = kv.Value;
                var mr = go.AddComponent<MeshRenderer>();
                var mats = new List<Material> { wallMat, lowMat };
                mats.AddRange(terrainMats);
                mr.sharedMaterials = mats.ToArray();
                mr.shadowCastingMode = ShadowCastingMode.On;
                GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
                if (v11Visual) go.SetActive(false);
            }
            info.CoverCount = coverHp.Count;
            info.DestCells = destCells;

            // 파괴 가능 엄폐물 루트 (CoverManager가 실행 시 obstacle_map.bytes로 상자를 만든다)
            var covers = GameObject.Find("Covers");
            if (covers == null) covers = new GameObject("Covers");
            if (covers.GetComponent<CoverManager>() == null) covers.AddComponent<CoverManager>();

            // 고정 스폰 지점은 쓰지 않는다 (서버가 인원 분포로 정함, game-spec 3장)
            var spawnRoot = GameObject.Find("SpawnPoints");
            if (spawnRoot != null) DestroyImmediate(spawnRoot);

            // v9: 씬의 섹터 격자·바닥을 맵 크기에 맞춘다 (v11: 24 x 12 섹터)
            string groundLog = "";
            var grid = UnityEngine.Object.FindAnyObjectByType<SectorGrid>();
            if (grid != null && (grid.sectorCountX != SectorGrid.DefaultSectorCountX || grid.sectorCountY != SectorGrid.DefaultSectorCountY ||
                                 grid.sectorSize != SectorGrid.DefaultSectorSize || grid.transform.Find("Ground") == null ||
                                 Mathf.Abs(grid.transform.Find("Ground").localScale.x - grid.WorldSizeX) > 0.5f))
            {
                grid.sectorSize = SectorGrid.DefaultSectorSize;
                grid.sectorCountX = SectorGrid.DefaultSectorCountX;
                grid.sectorCountY = SectorGrid.DefaultSectorCountY;
                EditorUtility.SetDirty(grid);
                groundLog = " | " + MapSetupTools.RebuildGround();
            }
            if (v11Visual && grid != null && grid.transform.Find("Ground") != null) grid.transform.Find("Ground").gameObject.SetActive(false);

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);

            return groundLog + $" [ObstacleMap] ({floorNote}) {bmpPath} ({imgW}x{imgH}) → wall {wallCells}, low {lowCells}, destructible {destCells} cells ({coverHp.Count} covers), {rects.Count} rects, " +
                   $"{meshes.Count} chunks, flag cells {flagCells}, spawn cells {spawnCells}, terrain hill {hillCells} / river {riverCells} / bridge {bridgeCells} cells ({terrainRects.Count} rects, {rails.Count} rails), hash 0x{hash:X8}, {sw.ElapsedMilliseconds}ms";
        }

        static Scene EnsureArenaOpen()
        {
            var active = EditorSceneManager.GetActiveScene();
            if (active.path == ArenaScene) return active;
            EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo();
            return EditorSceneManager.OpenScene(ArenaScene, OpenSceneMode.Single);
        }

        static Material GetOrCreateMaterial(string path, Color color)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            mat = new Material(shader) { enableInstancing = true };
            mat.SetColor("_BaseColor", color);
            mat.SetColor("_Color", color);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.1f);
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        ////////////////////////////////////////////////////////////////////
        // BMP (서버 ObstacleMap::LoadBmp와 동일 규칙)
        ////////////////////////////////////////////////////////////////////
        /// <summary>셀 값: Empty 0, Low 1, Wall 2, Dest 3 + level*16 (level 1~10, 체력 = level*10)</summary>
        public const byte CellFlag = 4, CellSpawn = 8;     // v8 진영전 마커 (해시 값, 종류는 빈 칸)

        /// <summary>
        /// v0.20 지형 색 (game-spec 21장, 서버 ObstacleMap::TerrainOf와 같음). 판정: 언덕 = 벽, 강 = 낮은 엄폐물, 다리 = 빈 칸.
        /// 임포터는 같은 색으로 지형 메시(언덕 윗면·절벽, 물면·강가, 다리)를 따로 만든다
        /// </summary>
        public const byte TerrainNone = 0, TerrainHill = 1, TerrainRiver = 2, TerrainBridge = 3;
        public static byte TerrainOf(byte r, byte g, byte b)
        {
            if (r >= 100 && r <= 140 && g >= 60 && g <= 100 && b >= 20 && b <= 60) return TerrainHill;     // 갈색 (120,80,40)
            if (r <= 100 && g >= 120 && g <= 200 && b >= 180) return TerrainRiver;                          // 파랑 (40,150,220)
            if (r >= 170 && r <= 230 && g >= 130 && g <= 190 && b >= 70 && b <= 130) return TerrainBridge;  // 황토 (200,160,100)
            return TerrainNone;
        }

        public static byte Classify(byte r, byte g, byte b)
        {
            if (r >= 150 && g <= 100 && b <= 100)
            {
                int level = 1 + (r - 150) * 9 / 105;
                return (byte)(ObstacleMap.Dest + level * 16);
            }
            if (b >= 150 && r <= 100 && g <= 100) return CellFlag;      // 파랑 = 깃발
            if (g >= 150 && r <= 100 && b <= 100) return CellSpawn;     // 초록 = 부활 거점
            switch (TerrainOf(r, g, b))     // v0.20 지형: 판정은 기존 종류로 (서버와 같음, 해시도)
            {
                case TerrainHill: return ObstacleMap.Wall;
                case TerrainRiver: return ObstacleMap.Low;
                case TerrainBridge: return ObstacleMap.Empty;
            }
            int lum = (299 * r + 587 * g + 114 * b) / 1000;
            if (lum < 64) return ObstacleMap.Wall;
            if (lum < 224) return ObstacleMap.Low;
            return ObstacleMap.Empty;
        }

        public static byte[] ReadBmp(string path, out int width, out int height) => ReadBmp(path, out width, out height, out _);

        /// <summary>BMP → 판정 셀 값 + 지형 종류(TerrainOf) 배열</summary>
        public static byte[] ReadBmp(string path, out int width, out int height, out byte[] terrain)
        {
            byte[] b = File.ReadAllBytes(path);
            if (b.Length < 54 || b[0] != 'B' || b[1] != 'M') throw new InvalidDataException("BMP 파일이 아닙니다: " + path);
            uint offBits = BitConverter.ToUInt32(b, 10);
            uint hdrSize = BitConverter.ToUInt32(b, 14);
            width = BitConverter.ToInt32(b, 18);
            height = BitConverter.ToInt32(b, 22);
            int bpp = BitConverter.ToUInt16(b, 28);
            uint compression = BitConverter.ToUInt32(b, 30);
            uint clrUsed = hdrSize >= 40 ? BitConverter.ToUInt32(b, 46) : 0;
            bool topDown = height < 0;
            if (topDown) height = -height;
            if (!(compression == 0 || (compression == 3 && bpp == 32)))
                throw new InvalidDataException("압축 BMP는 지원하지 않습니다 (24비트/16색/단색 비트맵으로 저장)");
            if (bpp != 1 && bpp != 4 && bpp != 8 && bpp != 24 && bpp != 32)
                throw new InvalidDataException("지원하지 않는 색 깊이: " + bpp);

            byte[] pal = null, palT = null;
            if (bpp <= 8)
            {
                int n = clrUsed != 0 ? (int)clrUsed : 1 << bpp;
                pal = new byte[n];
                palT = new byte[n];
                int po = 14 + (int)hdrSize;
                for (int i = 0; i < n; i++)
                {
                    pal[i] = Classify(b[po + i * 4 + 2], b[po + i * 4 + 1], b[po + i * 4]);
                    palT[i] = TerrainOf(b[po + i * 4 + 2], b[po + i * 4 + 1], b[po + i * 4]);
                }
            }
            int stride = ((width * bpp + 31) / 32) * 4;
            var cells = new byte[(long)SizeX * SizeZ];
            terrain = new byte[(long)SizeX * SizeZ];
            int useW = Math.Min(width, SizeX), useH = Math.Min(height, SizeZ);
            for (int row = 0; row < height; row++)
            {
                int rowFromTop = topDown ? row : height - 1 - row;
                int z = height - 1 - rowFromTop;
                if (z >= useH) continue;
                long p = offBits + (long)stride * row;
                for (int x = 0; x < useW; x++)
                {
                    byte t, k;
                    switch (bpp)
                    {
                        case 1: { int idx = (b[p + (x >> 3)] >> (7 - (x & 7))) & 1; t = idx < pal.Length ? pal[idx] : (byte)0; k = idx < palT.Length ? palT[idx] : (byte)0; break; }
                        case 4: { int v = b[p + (x >> 1)]; int idx = (x & 1) != 0 ? v & 0x0F : v >> 4; t = idx < pal.Length ? pal[idx] : (byte)0; k = idx < palT.Length ? palT[idx] : (byte)0; break; }
                        case 8: { int idx = b[p + x]; t = idx < pal.Length ? pal[idx] : (byte)0; k = idx < palT.Length ? palT[idx] : (byte)0; break; }
                        case 24: t = Classify(b[p + x * 3 + 2], b[p + x * 3 + 1], b[p + x * 3]); k = TerrainOf(b[p + x * 3 + 2], b[p + x * 3 + 1], b[p + x * 3]); break;
                        default: t = Classify(b[p + x * 4 + 2], b[p + x * 4 + 1], b[p + x * 4]); k = TerrainOf(b[p + x * 4 + 2], b[p + x * 4 + 1], b[p + x * 4]); break;
                    }
                    cells[(long)z * SizeX + x] = t;
                    terrain[(long)z * SizeX + x] = k;
                }
            }
            return cells;
        }

        public static uint Fnv1a(byte[] cells)
        {
            uint h = 2166136261u;
            for (long i = 0; i < cells.LongLength; i++) { h ^= cells[i]; h *= 16777619u; }
            return h;
        }

        /// <summary>
        /// 파괴 가능 엄폐물 번호: 같은 셀 값으로 상하좌우 이어진 칸 = 1개, z→x 순서로 처음 만나는 묶음부터 0,1,2... (서버 BuildCovers와 동일)
        /// 반환: 셀 → 엄폐물 id + 1 (0 = 없음), coverHp: id별 최대 체력
        /// </summary>
        public static ushort[] BuildCovers(byte[] cells, out List<byte> coverHp)
        {
            var coverOf = new ushort[cells.LongLength];
            coverHp = new List<byte>();
            var stack = new Stack<int>();
            for (int z = 0; z < SizeZ; z++)
                for (int x = 0; x < SizeX; x++)
                {
                    int i = z * SizeX + x;
                    byte v = cells[i];
                    if ((v & 3) != ObstacleMap.Dest || coverOf[i] != 0) continue;
                    if (coverHp.Count >= 65000) throw new InvalidDataException("파괴 가능 엄폐물이 너무 많습니다 (최대 65000)");
                    ushort mark = (ushort)(coverHp.Count + 1);
                    coverHp.Add((byte)((v >> 4) * 10));
                    coverOf[i] = mark;
                    stack.Push(i);
                    while (stack.Count > 0)
                    {
                        int cur = stack.Pop();
                        int cx = cur % SizeX, cz = cur / SizeX;
                        if (cx + 1 < SizeX) Visit(cur + 1);
                        if (cx - 1 >= 0) Visit(cur - 1);
                        if (cz + 1 < SizeZ) Visit(cur + SizeX);
                        if (cz - 1 >= 0) Visit(cur - SizeX);
                    }
                    void Visit(int j)
                    {
                        if (cells[j] != v || coverOf[j] != 0) return;
                        coverOf[j] = mark;
                        stack.Push(j);
                    }
                }
            return coverOf;
        }

        /// <summary>같은 셀 값의 인접 셀을 사각형으로 탐욕 병합 (행 방향 → 열 방향). Type = 종류(하위 2비트), Cover = 엄폐물 id</summary>
        public static List<ObstacleMap.RectCell> MergeRects(byte[] cells, ushort[] coverOf)
        {
            var done = new bool[cells.LongLength];
            var list = new List<ObstacleMap.RectCell>();
            for (int z = 0; z < SizeZ; z++)
            {
                long row = (long)z * SizeX;
                for (int x = 0; x < SizeX; x++)
                {
                    long i = row + x;
                    byte t = cells[i];
                    if (t == 0 || done[i]) continue;
                    int w = 1;
                    while (x + w < SizeX && cells[i + w] == t && !done[i + w] && w < 65535) w++;
                    int h = 1;
                    while (z + h < SizeZ && h < 65535)
                    {
                        long r2 = (long)(z + h) * SizeX + x;
                        bool ok = true;
                        for (int k = 0; k < w; k++)
                            if (cells[r2 + k] != t || done[r2 + k]) { ok = false; break; }
                        if (!ok) break;
                        h++;
                    }
                    for (int dz = 0; dz < h; dz++)
                        for (int dx = 0; dx < w; dx++)
                            done[(long)(z + dz) * SizeX + x + dx] = true;
                    byte type = (byte)(t & 3);
                    ushort cover = type == ObstacleMap.Dest ? (ushort)(coverOf[i] - 1) : ObstacleMap.NoCover;
                    list.Add(new ObstacleMap.RectCell { Type = type, X = x, Z = z, W = w, H = h, Cover = cover });
                    x += w - 1;
                }
            }
            return list;
        }

        ////////////////////////////////////////////////////////////////////
        // v0.20 지형 메시 (game-spec 21장)
        ////////////////////////////////////////////////////////////////////
        /// <summary>메시용 셀 종류 (서브메시 순서): 벽 2, 낮은 엄폐물 1, 언덕 5, 강 6, 다리 7, 강가 8</summary>
        public const byte VisHill = 5, VisRiver = 6, VisBridge = 7, VisBank = 8;
        public const float HillHeight = 3.2f, WaterY = 0.04f, BankY = 0.02f, DeckY = 0.08f, RailHeight = 0.75f, RailThick = 0.15f;

        /// <summary>판정 셀 + 지형 → 메시용 셀. 파괴 가능 엄폐물·빈 칸은 0, 강과 맞닿은(8방향) 빈 칸은 강가</summary>
        public static byte[] BuildVisualCells(byte[] cells, byte[] terrain, out long hill, out long river, out long bridge)
        {
            hill = river = bridge = 0;
            var vis = new byte[cells.LongLength];
            for (long i = 0; i < cells.LongLength; i++)
            {
                byte k = terrain[i];
                if (k == TerrainHill) { vis[i] = VisHill; hill++; }
                else if (k == TerrainRiver) { vis[i] = VisRiver; river++; }
                else if (k == TerrainBridge) { vis[i] = VisBridge; bridge++; }
                else if (cells[i] == ObstacleMap.Wall || cells[i] == ObstacleMap.Low) vis[i] = cells[i];
            }
            for (int z = 0; z < SizeZ; z++)
                for (int x = 0; x < SizeX; x++)
                {
                    long i = (long)z * SizeX + x;
                    if (vis[i] != 0 || cells[i] != ObstacleMap.Empty) continue;
                    bool near = false;
                    for (int dz = -1; dz <= 1 && !near; dz++)
                        for (int dx = -1; dx <= 1 && !near; dx++)
                        {
                            int nx = x + dx, nz = z + dz;
                            if (nx >= 0 && nz >= 0 && nx < SizeX && nz < SizeZ && terrain[(long)nz * SizeX + nx] == TerrainRiver) near = true;
                        }
                    if (near) vis[i] = VisBank;
                }
            return vis;
        }

        /// <summary>같은 값의 인접 셀을 사각형으로 탐욕 병합 (값 그대로, 0은 건너뜀)</summary>
        public static List<ObstacleMap.RectCell> MergeRaw(byte[] cells)
        {
            var done = new bool[cells.LongLength];
            var list = new List<ObstacleMap.RectCell>();
            for (int z = 0; z < SizeZ; z++)
                for (int x = 0; x < SizeX; x++)
                {
                    long i = (long)z * SizeX + x;
                    byte t = cells[i];
                    if (t == 0 || done[i]) continue;
                    int w = 1;
                    while (x + w < SizeX && cells[i + w] == t && !done[i + w]) w++;
                    int h = 1;
                    while (z + h < SizeZ)
                    {
                        long r2 = (long)(z + h) * SizeX + x;
                        bool ok = true;
                        for (int k = 0; k < w; k++)
                            if (cells[r2 + k] != t || done[r2 + k]) { ok = false; break; }
                        if (!ok) break;
                        h++;
                    }
                    for (int dz = 0; dz < h; dz++)
                        for (int dx = 0; dx < w; dx++)
                            done[(long)(z + dz) * SizeX + x + dx] = true;
                    list.Add(new ObstacleMap.RectCell { Type = t, X = x, Z = z, W = w, H = h, Cover = ObstacleMap.NoCover });
                    x += w - 1;
                }
            return list;
        }

        /// <summary>다리 난간: 다리 칸이 강 칸과 맞닿은 변을 따라 (다리 칸 안쪽 RailThick). 반환 Rect = 월드 XZ 사각형</summary>
        public static List<Rect> BuildBridgeRails(byte[] terrain)
        {
            var rails = new List<Rect>();
            bool Is(int x, int z, byte k) => x >= 0 && z >= 0 && x < SizeX && z < SizeZ && terrain[(long)z * SizeX + x] == k;
            // 남·북 변: 행마다 이어진 구간
            for (int side = 0; side < 2; side++)
            {
                int dz = side == 0 ? -1 : 1;
                for (int z = 0; z < SizeZ; z++)
                    for (int x = 0; x < SizeX; x++)
                    {
                        if (!(Is(x, z, TerrainBridge) && Is(x, z + dz, TerrainRiver))) continue;
                        int x0 = x;
                        while (x < SizeX && Is(x, z, TerrainBridge) && Is(x, z + dz, TerrainRiver)) x++;
                        float zz = side == 0 ? z : z + 1 - RailThick;
                        rails.Add(new Rect(x0, zz, x - x0, RailThick));
                    }
            }
            // 서·동 변: 열마다
            for (int side = 0; side < 2; side++)
            {
                int dx = side == 0 ? -1 : 1;
                for (int x = 0; x < SizeX; x++)
                    for (int z = 0; z < SizeZ; z++)
                    {
                        if (!(Is(x, z, TerrainBridge) && Is(x + dx, z, TerrainRiver))) continue;
                        int z0 = z;
                        while (z < SizeZ && Is(x, z, TerrainBridge) && Is(x + dx, z, TerrainRiver)) z++;
                        float xx = side == 0 ? x : x + 1 - RailThick;
                        rails.Add(new Rect(xx, z0, RailThick, z - z0));
                    }
            }
            return rails;
        }

        /// <summary>
        /// 청크 메시. 서브메시: 0 벽, 1 낮은 엄폐물, 2 언덕 윗면, 3 절벽(언덕 옆면), 4 물면, 5 강가, 6 다리(상판·난간)
        /// </summary>
        static Mesh BuildChunkMesh(List<ObstacleMap.RectCell> rects, List<Rect> rails, float wallH, float lowH)
        {
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var uv = new List<Vector2>();     // 윗면 = 월드 X·Z, 옆면 = 둘레 방향·높이 (1m = 1). 낮은 엄폐물 줄무늬·지형 노이즈 텍스처용
            var tris = new List<int>[7];
            for (int i = 0; i < tris.Length; i++) tris[i] = new List<int>();
            Vector2 UV(Vector3 p, Vector3 normal)
            {
                if (normal == Vector3.up) return new Vector2(p.x, p.z);
                return new Vector2(Mathf.Abs(normal.x) > 0.5f ? p.z : p.x, p.y);
            }
            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, List<int> t)
            {
                int s = v.Count;
                v.Add(a); v.Add(b); v.Add(c); v.Add(d);
                n.Add(normal); n.Add(normal); n.Add(normal); n.Add(normal);
                uv.Add(UV(a, normal)); uv.Add(UV(b, normal)); uv.Add(UV(c, normal)); uv.Add(UV(d, normal));
                t.Add(s); t.Add(s + 1); t.Add(s + 2);
                t.Add(s); t.Add(s + 2); t.Add(s + 3);
            }
            void Box(float x0, float z0, float x1, float z1, float y0, float y1, List<int> top, List<int> side)
            {
                Quad(new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0), Vector3.up, top);          // 윗면
                Quad(new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), new Vector3(x1, y0, z0), Vector3.back, side);        // 남
                Quad(new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), new Vector3(x0, y0, z1), Vector3.forward, side);     // 북
                Quad(new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0), new Vector3(x0, y0, z0), Vector3.left, side);        // 서
                Quad(new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), new Vector3(x1, y0, z1), Vector3.right, side);       // 동
            }
            foreach (var r in rects)
            {
                float x0 = r.X, x1 = r.X + r.W, z0 = r.Z, z1 = r.Z + r.H;
                switch (r.Type)
                {
                    case ObstacleMap.Wall: Box(x0, z0, x1, z1, 0, wallH, tris[0], tris[0]); break;
                    case ObstacleMap.Low: Box(x0, z0, x1, z1, 0, lowH, tris[1], tris[1]); break;
                    case VisHill: Box(x0, z0, x1, z1, 0, HillHeight, tris[2], tris[3]); break;
                    case VisRiver: Quad(new Vector3(x0, WaterY, z0), new Vector3(x0, WaterY, z1), new Vector3(x1, WaterY, z1), new Vector3(x1, WaterY, z0), Vector3.up, tris[4]); break;
                    case VisBank: Quad(new Vector3(x0, BankY, z0), new Vector3(x0, BankY, z1), new Vector3(x1, BankY, z1), new Vector3(x1, BankY, z0), Vector3.up, tris[5]); break;
                    case VisBridge: Box(x0, z0, x1, z1, 0, DeckY, tris[6], tris[6]); break;
                }
            }
            if (rails != null)
                foreach (var rr in rails)
                    Box(rr.xMin, rr.yMin, rr.xMax, rr.yMax, DeckY, DeckY + RailHeight, tris[6], tris[6]);
            var mesh = new Mesh { indexFormat = v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(v);
            mesh.SetNormals(n);
            mesh.SetUVs(0, uv);
            mesh.subMeshCount = tris.Length;
            for (int i = 0; i < tris.Length; i++) mesh.SetTriangles(tris[i], i);
            mesh.RecalculateBounds();
            mesh.UploadMeshData(false);
            return mesh;
        }
    }
}
