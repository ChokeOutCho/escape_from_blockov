using System;
using System.Collections.Generic;
using System.IO;
using Blockov.Game;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Blockov.EditorTools
{
    /// <summary>
    /// 게임 맵 에셋 도구 (메뉴: Blockov/Map/Antarctic ...). v18부터 게임 맵 = 남극 맵 (game-spec 31장). 이름은 v11 때 것을 그대로 쓴다
    ///  - 맵 데이터: 저장소 map/antarctic/out/ (bake_antarctic.py: objects.json, ground.raw, asset_types.json / build_models.js: models.json)
    ///  - 에셋은 대응표(Assets/MapAssets/Antarctic/MapAssetCatalog.asset)로 따로 뺀다. 에셋 교체 = 대응표의 프리팹 칸만 바꾸고 다시 적용
    ///  1) Create Assets: models.json → 종류별 메시·프리팹 + 대응표. 다른 폴더의 진짜 에셋을 넣은 칸은 건드리지 않는다.
    ///     모든 모델은 머티리얼 하나(팔레트 텍스처)를 같이 쓴다 → 청크마다 메시 하나로 합쳐진다
    ///  2) Build Preview Scene: Assets/Scenes/MapAntarcticPreview.unity에 맵을 세운다 (확인용)
    ///  3) Apply to TestArena: BMP 판정 임포트(ObstacleMapImporter) + TestArena의 "MapV11"에 바닥·물·빙붕 옆면·오브젝트를
    ///     128m 청크로 합친 메시로 세운다(Assets/Map/Generated/MapV11Chunks.asset). 셀 메시·바닥 판은 숨김.
    ///     파괴 가능 상자는 CoverManager가 실행 시 만든다(모델 = Resources/Map/CoverCrate)
    /// </summary>
    public static class MapV11Builder
    {
        const string AssetRoot = "Assets/MapAssets/Antarctic";
        const string PlaceholderDir = AssetRoot + "/Models";
        const string CratePrefabPath = "Assets/Resources/Map/CoverCrate.prefab";     // CoverManager.CratePath
        const string MaterialDir = AssetRoot + "/Materials";
        const string CatalogPath = AssetRoot + "/MapAssetCatalog.asset";
        const string ScenePath = "Assets/Scenes/MapAntarcticPreview.unity";

        const float WaterY = -2.5f;     // 바다·균열 물 높이. 땅 가장자리는 얼음 옆면(IceEdge)으로 이만큼 내려간다

        static string DataDir => Path.GetFullPath(Path.Combine(Application.dataPath, "../../../map/antarctic/out"));

        // ---- JSON 구조 (JsonUtility) ----
        [Serializable] class TypeInfo { public string type, name, fit, rot, note; public float ref_w = 4, ref_d = 4, height = 2; public int count; }
        [Serializable] class TypeFile { public string[] ground_materials; public TypeInfo[] types; }
        [Serializable] class ModelInfo { public string type; public int variant; public float[] v; public int[] c, t; }     // 정점 xyz, 정점별 팔레트 번호, 삼각형
        [Serializable] class ModelFile { public string[] palette; public ModelInfo[] models; }
        [Serializable] class MapObj { public string type, solid; public float x, z, rot, w, d; public int variant, hp; }
        [Serializable] class ObjFile { public string map; public int width, height; public float plateau_height = 5f; public string[] ground_materials; public MapObj[] objects; }

        ////////////////////////////////////////////////////////////////////
        // 1) 임시 에셋 + 대응표
        ////////////////////////////////////////////////////////////////////
        [MenuItem("Blockov/Map/Antarctic - Create Assets", priority = 40)]
        public static void CreatePlaceholdersMenu() => Debug.Log(CreatePlaceholders());

        public static string CreatePlaceholders()
        {
            var path = Path.Combine(DataDir, "asset_types.json");
            if (!File.Exists(path)) return $"[MapV11] {path} 없음 → map/antarctic에서 python bake_antarctic.py 먼저 실행";
            var tf = JsonUtility.FromJson<TypeFile>(File.ReadAllText(path));
            var modelPath = Path.Combine(DataDir, "models.json");
            if (!File.Exists(modelPath)) return $"[MapV11] {modelPath} 없음 → map/antarctic에서 node build_models.js 먼저 실행";
            var mf = JsonUtility.FromJson<ModelFile>(File.ReadAllText(modelPath));
            EnsureFolder(AssetRoot); EnsureFolder(PlaceholderDir); EnsureFolder(MaterialDir);
            var palette = PaletteMaterial(mf.palette);

            var cat = AssetDatabase.LoadAssetAtPath<MapAssetCatalog>(CatalogPath);
            if (cat == null)
            {
                cat = ScriptableObject.CreateInstance<MapAssetCatalog>();
                AssetDatabase.CreateAsset(cat, CatalogPath);
            }
            int made = 0, kept = 0;
            foreach (var t in tf.types)
            {
                var e = cat.Find(t.type);
                if (e == null) { e = new MapAssetCatalog.Entry { type = t.type }; cat.entries.Add(e); }
                e.refSize = new Vector2(t.ref_w, t.ref_d);
                e.height = t.height;
                e.fit = t.fit == "uniform" ? MapAssetCatalog.Fit.Uniform : t.fit == "none" ? MapAssetCatalog.Fit.None : MapAssetCatalog.Fit.XZ;
                e.sampleHeight = false;     // 남극 맵은 완전 평지
                e.note = $"{t.name} · {t.note} (맵에 {t.count}개)";
                bool hasReal = false;
                if (e.prefabs != null)
                    foreach (var p in e.prefabs)
                        if (p != null && !AssetDatabase.GetAssetPath(p).StartsWith(PlaceholderDir)) hasReal = true;
                if (hasReal) { kept++; continue; }   // 진짜 에셋을 넣은 칸은 그대로
                var list = new List<GameObject>();
                foreach (var m in mf.models) if (m.type == t.type) list.Add(BuildModel(m, mf.palette.Length, palette, $"{PlaceholderDir}/{m.type}{(m.variant > 0 ? "_" + m.variant : "")}.prefab"));
                if (list.Count == 0) { Debug.LogWarning($"[MapV11] models.json에 {t.type} 없음"); continue; }
                e.prefabs = list.ToArray();
                made += list.Count;
            }
            foreach (var m in mf.models) if (m.type == "crate") BuildModel(m, mf.palette.Length, palette, CratePrefabPath);
            // 바닥 재질
            var names = tf.ground_materials ?? Array.Empty<string>();
            foreach (var n in names)
            {
                var g = cat.ground.Find(x => x != null && x.name == n);
                if (g == null) { g = new MapAssetCatalog.GroundEntry { name = n }; cat.ground.Add(g); }
                if (g.material == null) g.material = Mat("Ground_" + n, GroundColor(n), n == "lake" || n == "sea" ? 0.8f : 0.05f);
            }
            if (cat.water == null) cat.water = Mat("Water", new Color(0.10f, 0.30f, 0.44f), 0.85f);
            if (cat.cliff == null) cat.cliff = Mat("IceEdge", new Color(0.56f, 0.78f, 0.90f), 0.3f);     // 빙붕 옆면
            cat.ResetCache();
            EditorUtility.SetDirty(cat);
            AssetDatabase.SaveAssets();
            return $"[MapV11] 대응표 {CatalogPath}: 모델 프리팹 {made}개, 진짜 에셋 칸 {kept}개 유지, 바닥 재질 {names.Length}개";
        }

        /// <summary>팔레트 텍스처(가로로 색 1칸씩) + 그 텍스처를 쓰는 URP Lit 머티리얼 하나</summary>
        static Material PaletteMaterial(string[] colors)
        {
            string texPath = MaterialDir + "/T_Palette.png";
            var tex = new Texture2D(colors.Length, 1, TextureFormat.RGBA32, false);
            for (int i = 0; i < colors.Length; i++)
            {
                ColorUtility.TryParseHtmlString(colors[i], out var c);
                tex.SetPixel(i, 0, c);
            }
            tex.Apply();
            File.WriteAllBytes(texPath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(texPath);
            var imp = (TextureImporter)AssetImporter.GetAtPath(texPath);
            imp.filterMode = FilterMode.Point;
            imp.wrapMode = TextureWrapMode.Clamp;
            imp.mipmapEnabled = false;
            imp.textureCompression = TextureImporterCompression.Uncompressed;
            imp.npotScale = TextureImporterNPOTScale.None;
            imp.SaveAndReimport();
            var mat = Mat("Palette", Color.white, 0.08f);
            mat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(texPath));
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>models.json 한 개 → 메시 에셋(&lt;프리팹 경로&gt;의 이름_mesh.asset, 있으면 내용만 갱신) + 프리팹. 피벗 = 바닥 중앙</summary>
        static GameObject BuildModel(ModelInfo m, int colors, Material mat, string prefabPath)
        {
            string name = m.type + (m.variant > 0 ? "_" + m.variant : "");
            string meshPath = $"{PlaceholderDir}/{name}_mesh.asset";
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
            bool isNew = mesh == null;
            if (isNew) mesh = new Mesh();
            mesh.Clear();
            mesh.name = name;
            int n = m.v.Length / 3;
            var v = new Vector3[n];
            var uv = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                v[i] = new Vector3(m.v[i * 3], m.v[i * 3 + 1], m.v[i * 3 + 2]);
                uv[i] = new Vector2((m.c[i] + 0.5f) / colors, 0.5f);
            }
            mesh.vertices = v;
            mesh.uv = uv;
            mesh.triangles = m.t;
            mesh.RecalculateNormals();     // 면마다 정점이 따로라 각진 음영
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            if (isNew) AssetDatabase.CreateAsset(mesh, meshPath);
            else EditorUtility.SetDirty(mesh);

            var go = new GameObject(name);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            var prefab = PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
            UnityEngine.Object.DestroyImmediate(go);
            return prefab;
        }

        static Material Mat(string name, Color color, float smooth)
        {
            var path = $"{MaterialDir}/M_{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            mat = new Material(shader) { enableInstancing = true };   // URP Lit 에셋 (WebGL 분홍 방지)
            mat.SetColor("_BaseColor", color);
            mat.SetColor("_Color", color);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smooth);
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        static Color GroundColor(string n) => n switch
        {
            "snow" => new Color(0.86f, 0.90f, 0.93f),
            "packed_snow" => new Color(0.70f, 0.77f, 0.82f),
            "ice_runway" => new Color(0.55f, 0.72f, 0.82f),
            "indoor" => new Color(0.62f, 0.64f, 0.66f),
            "ice_bridge" => new Color(0.66f, 0.80f, 0.87f),
            "shelf_edge" => new Color(0.76f, 0.86f, 0.92f),
            "sand" => new Color(0.89f, 0.80f, 0.59f),
            "grass" => new Color(0.48f, 0.67f, 0.32f),
            "dirt" => new Color(0.80f, 0.67f, 0.45f),
            "paved" => new Color(0.47f, 0.48f, 0.50f),
            "base_floor" => new Color(0.59f, 0.61f, 0.67f),
            "cliff" => new Color(0.50f, 0.45f, 0.40f),
            "plateau_grass" => new Color(0.56f, 0.73f, 0.38f),
            "bridge_deck" => new Color(0.59f, 0.55f, 0.50f),
            "lake" => new Color(0.17f, 0.49f, 0.77f),
            "sea" => new Color(0.11f, 0.38f, 0.66f),
            _ => Color.magenta,
        };

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            var parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        ////////////////////////////////////////////////////////////////////
        // 2) 미리보기 씬 세우기
        ////////////////////////////////////////////////////////////////////
        [MenuItem("Blockov/Map/Antarctic - Build Preview Scene", priority = 41)]
        public static void BuildPreviewMenu() => Debug.Log(BuildPreview());

        public static string BuildPreview()
        {
            var cat = AssetDatabase.LoadAssetAtPath<MapAssetCatalog>(CatalogPath);
            if (cat == null) return "[MapV11] 대응표 없음 → Antarctic - Create Assets 먼저";
            var objPath = Path.Combine(DataDir, "objects.json");
            if (!File.Exists(objPath)) return $"[MapV11] {objPath} 없음";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var of = JsonUtility.FromJson<ObjFile>(File.ReadAllText(objPath));
            int W = of.width, H = of.height;
            float ph = of.plateau_height;
            var groundIdx = ReadRaw(Path.Combine(DataDir, "ground.raw"), W, H);
            var height = ReadRaw(Path.Combine(DataDir, "height.raw"), W, H) ?? new byte[W * H];     // 남극 맵은 height.raw 없음(평지)
            if (groundIdx == null) return "[MapV11] ground.raw 읽기 실패 (bake_antarctic.py 다시 실행)";
            string[] gnames = of.ground_materials ?? Array.Empty<string>();

            EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var root = new GameObject("MapV11");

            // 물: 맵보다 넓은 판 하나 (바다·호수 칸은 바닥을 만들지 않아 물이 보인다)
            var water = GameObject.CreatePrimitive(PrimitiveType.Plane);
            UnityEngine.Object.DestroyImmediate(water.GetComponent<Collider>());
            water.name = "Water";
            water.transform.SetParent(root.transform, false);
            water.transform.position = new Vector3(W * 0.5f, WaterY, H * 0.5f);
            water.transform.localScale = new Vector3(W * 0.16f, 1f, H * 0.2f);   // Plane = 10m
            water.GetComponent<Renderer>().sharedMaterial = cat.water;

            // 바닥: 재질별로 같은 높이 칸을 사각형으로 묶어 메시
            int sea = Array.IndexOf(gnames, "sea"), lake = Array.IndexOf(gnames, "lake"), cliffI = Array.IndexOf(gnames, "cliff");
            var groundRoot = new GameObject("Ground"); groundRoot.transform.SetParent(root.transform, false);
            var key = new int[W * H];
            for (int i = 0; i < W * H; i++)
            {
                int g = groundIdx[i];
                bool top = height[i] >= 250;
                key[i] = (g == sea || g == lake || g == cliffI) ? -1 : g * 2 + (top ? 1 : 0);
            }
            int quads = 0;
            for (int g = 0; g < gnames.Length; g++)
            {
                var mat = cat.GroundMaterial(gnames[g]);
                for (int top = 0; top < 2; top++)
                {
                    var rects = MergeRects(key, W, H, g * 2 + top);
                    if (rects.Count == 0) continue;
                    var mesh = QuadMesh(rects, top == 1 ? ph : 0f);
                    quads += rects.Count;
                    MeshObject(groundRoot.transform, $"Ground_{gnames[g]}{(top == 1 ? "_top" : "")}", mesh, mat);
                }
            }
            MeshObject(groundRoot.transform, "IceEdge", EdgeMesh(key, W, H, WaterY - 0.5f), cat.cliff);
            // 절벽(고지 고리·해안 바위): 고지 옆이면 고지 높이, 아니면 해안 높이로 세운 상자
            var ck = new int[W * H];
            for (int z = 0; z < H; z++)
                for (int x = 0; x < W; x++)
                {
                    int i = z * W + x;
                    if (groundIdx[i] != cliffI) { ck[i] = -1; continue; }
                    bool nearTop = false;
                    for (int dz = -3; dz <= 3 && !nearTop; dz++)
                        for (int dx = -3; dx <= 3 && !nearTop; dx++)
                        {
                            int xx = x + dx, zz = z + dz;
                            if (xx >= 0 && xx < W && zz >= 0 && zz < H && height[zz * W + xx] >= 250) nearTop = true;
                        }
                    ck[i] = nearTop ? 1 : 0;
                }
            for (int k = 0; k < 2; k++)
            {
                var rects = MergeRects(ck, W, H, k);
                if (rects.Count == 0) continue;
                MeshObject(groundRoot.transform, k == 1 ? "Cliff_plateau" : "Cliff_coast", BoxMesh(rects, k == 1 ? ph : cat.coastCliffHeight), cat.cliff);
            }

            // 오브젝트
            var objRoot = new GameObject("Objects"); objRoot.transform.SetParent(root.transform, false);
            var groups = new Dictionary<string, Transform>();
            var missing = new Dictionary<string, int>();
            int placed = 0;
            foreach (var o in of.objects)
            {
                var e = cat.Find(o.type);
                var prefab = MapAssetCatalog.Pick(e, o.variant);
                if (prefab == null) { missing.TryGetValue(o.type, out int c); missing[o.type] = c + 1; continue; }
                if (!groups.TryGetValue(o.type, out var parent))
                {
                    parent = new GameObject(o.type).transform; parent.SetParent(objRoot.transform, false); groups[o.type] = parent;
                }
                var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
                float y = 0f;
                if (e.sampleHeight)
                {
                    int cx = Mathf.Clamp((int)o.x, 0, W - 1), cz = Mathf.Clamp((int)o.z, 0, H - 1);
                    y = height[cz * W + cx] >= 250 ? ph : 0f;
                }
                go.transform.position = new Vector3(o.x, y, o.z);
                go.transform.rotation = Quaternion.Euler(0f, o.rot, 0f);
                var rs = e.refSize;
                switch (e.fit)
                {
                    case MapAssetCatalog.Fit.Uniform:
                        float s = rs.x > 0.01f ? o.w / rs.x : 1f;
                        go.transform.localScale = new Vector3(s, s, s);
                        break;
                    case MapAssetCatalog.Fit.XZ:
                        go.transform.localScale = new Vector3(rs.x > 0.01f ? o.w / rs.x : 1f, 1f, rs.y > 0.01f ? o.d / rs.y : 1f);
                        break;
                }
                GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
                placed++;
            }

            // 카메라: 맵 가운데 위에서 비스듬히
            var cam = Camera.main;
            if (cam != null)
            {
                cam.transform.position = new Vector3(W * 0.5f, 380f, H * 0.5f - 260f);
                cam.transform.rotation = Quaternion.Euler(55f, 0f, 0f);
                cam.farClipPlane = 2000f;
            }

            EditorSceneManager.SaveScene(scene, ScenePath);
            var miss = new List<string>();
            foreach (var kv in missing) miss.Add($"{kv.Key}({kv.Value})");
            return $"[MapV11] {ScenePath}: 바닥 사각형 {quads}, 오브젝트 {placed}개" +
                   (miss.Count > 0 ? $", 프리팹 없어 건너뜀: {string.Join(", ", miss)}" : "") + $", {sw.ElapsedMilliseconds}ms";
        }

        ////////////////////////////////////////////////////////////////////
        // 3) 게임 씬(TestArena)에 적용 (v18 남극 맵, game-spec 31장)
        ////////////////////////////////////////////////////////////////////
        public const string ArenaRootName = "MapV11";
        const string ArenaMeshPath = "Assets/Map/Generated/MapV11Chunks.asset";
        const int ArenaChunk = 128;
        static readonly HashSet<string> ArenaSkipTypes = new HashSet<string> { "weapon_rack", "stairs", "ramp" };

        [MenuItem("Blockov/Map/Antarctic - Apply to TestArena (game)", priority = 42)]
        public static void ApplyToArenaMenu() => Debug.Log(ApplyToArena());

        public static string ApplyToArena()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var log = new System.Text.StringBuilder();
            log.Append(CreatePlaceholders()).Append(" | ");     // 모델(models.json)이 바뀌었을 수 있으니 늘 갱신한다. 진짜 에셋 칸은 유지
            var cat = AssetDatabase.LoadAssetAtPath<MapAssetCatalog>(CatalogPath);
            if (cat == null) return log + "[MapV11] 대응표를 만들지 못함";
            var objPath = Path.Combine(DataDir, "objects.json");
            if (!File.Exists(objPath)) return log + $"[MapV11] {objPath} 없음 → map/antarctic에서 python bake_antarctic.py 실행";

            // 1) 판정: BMP → Resources/Map/obstacle_map.bytes · Covers · 섹터 격자 (TestArena를 연다)
            log.Append(ObstacleMapImporter.Import(ObstacleMapImporter.DefaultBmpPath, 2.5f, 1.1f, 256)).Append(" | ");
            var scene = EditorSceneManager.GetActiveScene();

            // 2) 셀 메시·바닥 판 숨기기 (판정은 obstacle_map.bytes)
            var obstacles = GameObject.Find("Obstacles");
            if (obstacles != null) foreach (Transform t in obstacles.transform) t.gameObject.SetActive(false);
            var grid = UnityEngine.Object.FindAnyObjectByType<SectorGrid>();
            var oldGround = grid != null ? grid.transform.Find("Ground") : null;
            if (oldGround != null) oldGround.gameObject.SetActive(false);

            // 3) 화면 메시
            var of = JsonUtility.FromJson<ObjFile>(File.ReadAllText(objPath));
            int W = of.width, H = of.height;
            var groundIdx = ReadRaw(Path.Combine(DataDir, "ground.raw"), W, H);
            if (groundIdx == null) return log + "[MapV11] ground.raw 읽기 실패";
            string[] gnames = of.ground_materials ?? Array.Empty<string>();

            var old = GameObject.Find(ArenaRootName);
            if (old != null) UnityEngine.Object.DestroyImmediate(old);
            Directory.CreateDirectory(Path.GetDirectoryName(ArenaMeshPath));
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(ArenaMeshPath) != null) AssetDatabase.MoveAssetToTrash(ArenaMeshPath);   // 이전 메시는 휴지통으로
            var container = ScriptableObject.CreateInstance<ObstacleChunkSet>();
            AssetDatabase.CreateAsset(container, ArenaMeshPath);
            var root = new GameObject(ArenaRootName);
            int meshCount = 0;
            void AddMesh(Transform parent, string name, Mesh mesh, Material mat, ShadowCastingMode shadow)
            {
                mesh.name = name;
                AssetDatabase.AddObjectToAsset(mesh, container);
                var go = new GameObject(name);
                go.transform.SetParent(parent, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = shadow;
                GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
                meshCount++;
            }

            // 물: 맵보다 넓은 판 (바다·호수 칸은 바닥이 없어 물이 보인다)
            var water = GameObject.CreatePrimitive(PrimitiveType.Plane);
            UnityEngine.Object.DestroyImmediate(water.GetComponent<Collider>());
            water.name = "Water";
            water.transform.SetParent(root.transform, false);
            water.transform.position = new Vector3(W * 0.5f, WaterY, H * 0.5f);
            water.transform.localScale = new Vector3(W * 0.16f, 1f, H * 0.2f);
            var wr = water.GetComponent<Renderer>();
            wr.sharedMaterial = cat.water;
            wr.shadowCastingMode = ShadowCastingMode.Off;

            // 바닥 (평평): 재질별 사각형
            int sea = Array.IndexOf(gnames, "sea"), lake = Array.IndexOf(gnames, "lake"), cliffI = Array.IndexOf(gnames, "cliff");
            var groundRoot = new GameObject("Ground"); groundRoot.transform.SetParent(root.transform, false);
            var key = new int[W * H];
            for (int i = 0; i < W * H; i++) { int g = groundIdx[i]; key[i] = (g == sea || g == lake || g == cliffI) ? -1 : g; }
            int quads = 0;
            for (int g = 0; g < gnames.Length; g++)
            {
                var rects = MergeRects(key, W, H, g);
                if (rects.Count == 0) continue;
                quads += rects.Count;
                AddMesh(groundRoot.transform, $"Ground_{gnames[g]}", QuadMesh(rects, 0f), cat.GroundMaterial(gnames[g]), ShadowCastingMode.Off);
            }
            // 빙붕 옆면: 땅 칸이 물(바다·균열·호수)과 맞닿은 변마다 물 아래까지 내려가는 면
            AddMesh(groundRoot.transform, "IceEdge", EdgeMesh(key, W, H, WaterY - 0.5f), cat.cliff, ShadowCastingMode.Off);
            // 절벽 (고지 고리·해안 바위): 평평한 화면이라 높이는 coastCliffHeight 하나
            var ck = new int[W * H];
            for (int i = 0; i < W * H; i++) ck[i] = groundIdx[i] == cliffI ? 0 : -1;
            var cliffRects = MergeRects(ck, W, H, 0);
            if (cliffRects.Count > 0) AddMesh(groundRoot.transform, "Cliff", BoxMesh(cliffRects, Mathf.Max(ObstacleMap.BlockingWallMinHeight, cat.coastCliffHeight)), cat.cliff, ShadowCastingMode.On);

            // 오브젝트: 프리팹의 메시들을 청크(128m)·재질별로 합친다
            var parts = new Dictionary<GameObject, List<(Mesh mesh, int sub, Material mat, Matrix4x4 m)>>();
            s_prefabHeight.Clear();
            List<(Mesh mesh, int sub, Material mat, Matrix4x4 m)> PartsOf(GameObject prefab)
            {
                if (parts.TryGetValue(prefab, out var l)) return l;
                l = new List<(Mesh, int, Material, Matrix4x4)>();
                var inv = prefab.transform.worldToLocalMatrix;
                foreach (var mf in prefab.GetComponentsInChildren<MeshFilter>(true))
                {
                    var mr = mf.GetComponent<MeshRenderer>();
                    if (mf.sharedMesh == null || mr == null) continue;
                    var mats = mr.sharedMaterials;
                    for (int sm = 0; sm < mf.sharedMesh.subMeshCount; sm++)
                        l.Add((mf.sharedMesh, sm, mats.Length > 0 ? mats[Mathf.Min(sm, mats.Length - 1)] : cat.cliff, inv * mf.transform.localToWorldMatrix));
                }
                parts[prefab] = l;
                return l;
            }
            var batches = new Dictionary<(int cx, int cz, Material mat), List<CombineInstance>>();
            var missing = new Dictionary<string, int>();
            int placed = 0, skipped = 0;
            foreach (var o in of.objects)
            {
                if (ArenaSkipTypes.Contains(o.type) || o.solid == "destructible") { skipped++; continue; }
                var e = cat.Find(o.type);
                var prefab = MapAssetCatalog.Pick(e, o.variant);
                if (prefab == null) { missing.TryGetValue(o.type, out int c); missing[o.type] = c + 1; continue; }
                var rs = e.refSize;
                Vector3 scale = Vector3.one;
                if (e.fit == MapAssetCatalog.Fit.Uniform) { float k = rs.x > 0.01f ? o.w / rs.x : 1f; scale = new Vector3(k, k, k); }
                else if (e.fit == MapAssetCatalog.Fit.XZ) scale = new Vector3(rs.x > 0.01f ? o.w / rs.x : 1f, 1f, rs.y > 0.01f ? o.d / rs.y : 1f);
                // 2026-12-11: 올라설 수 없는 오브젝트(벽·숲)는 높이 7m(ObstacleMap.BlockingWallMinHeight) 이상으로 늘린다 (낮은 구조물과 헷갈리지 않게)
                if (o.solid == "wall" || o.solid == "grove")
                {
                    float h = PrefabHeight(prefab, PartsOf(prefab)) * scale.y;
                    if (h > 0.01f && h < ObstacleMap.BlockingWallMinHeight) scale.y *= ObstacleMap.BlockingWallMinHeight / h;
                }
                var m = Matrix4x4.TRS(new Vector3(o.x, 0f, o.z), Quaternion.Euler(0f, o.rot, 0f), scale);
                int cx = Mathf.Clamp((int)o.x / ArenaChunk, 0, W / ArenaChunk), cz = Mathf.Clamp((int)o.z / ArenaChunk, 0, H / ArenaChunk);
                foreach (var p in PartsOf(prefab))
                {
                    var k2 = (cx, cz, p.mat);
                    if (!batches.TryGetValue(k2, out var list)) batches[k2] = list = new List<CombineInstance>();
                    list.Add(new CombineInstance { mesh = p.mesh, subMeshIndex = p.sub, transform = m * p.m });
                }
                placed++;
            }
            var objRoot = new GameObject("Objects"); objRoot.transform.SetParent(root.transform, false);
            long verts = 0;
            foreach (var kv in batches)
            {
                var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
                mesh.CombineMeshes(kv.Value.ToArray(), true, true);
                mesh.RecalculateBounds();
                verts += mesh.vertexCount;
                string mn = kv.Key.mat != null ? kv.Key.mat.name : "null";
                AddMesh(objRoot.transform, $"Obj_{kv.Key.cx}_{kv.Key.cz}_{mn}", mesh, kv.Key.mat, ShadowCastingMode.On);
            }

            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            var miss = new List<string>();
            foreach (var kv in missing) miss.Add($"{kv.Key}({kv.Value})");
            return log + $"[MapV11] TestArena에 적용: 바닥 사각형 {quads}, 절벽 {cliffRects.Count}, 오브젝트 {placed}개(건너뜀 {skipped}) → 메시 {meshCount}개·정점 {verts}" +
                   (miss.Count > 0 ? $", 프리팹 없어 건너뜀: {string.Join(", ", miss)}" : "") + $", {sw.ElapsedMilliseconds}ms";
        }

        static readonly Dictionary<GameObject, float> s_prefabHeight = new Dictionary<GameObject, float>();
        /// <summary>프리팹 메시들의 꼭대기 높이 (프리팹 기준, 피벗 = 바닥)</summary>
        static float PrefabHeight(GameObject prefab, List<(Mesh mesh, int sub, Material mat, Matrix4x4 m)> parts)
        {
            if (s_prefabHeight.TryGetValue(prefab, out float h)) return h;
            h = 0f;
            foreach (var p in parts)
            {
                var b = p.mesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var c = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                    h = Mathf.Max(h, p.m.MultiplyPoint3x4(c).y);
                }
            }
            s_prefabHeight[prefab] = h;
            return h;
        }

        /// <summary>bake_map.py의 .raw (W×H 바이트, z = 0 줄부터 = 월드 z와 같은 순서) → [z * W + x]</summary>
        static byte[] ReadRaw(string path, int W, int H)
        {
            if (!File.Exists(path)) return null;
            var r = File.ReadAllBytes(path);
            return r.Length == W * H ? r : null;
        }

        /// <summary>key가 같은 칸을 가로로 이은 뒤 아래위로 같은 폭끼리 합친 사각형 (x, z, w, d)</summary>
        static List<RectInt> MergeRects(int[] key, int W, int H, int want)
        {
            var done = new bool[W * H];
            var list = new List<RectInt>();
            for (int z = 0; z < H; z++)
                for (int x = 0; x < W; x++)
                {
                    int i = z * W + x;
                    if (done[i] || key[i] != want) continue;
                    int w = 1;
                    while (x + w < W && !done[i + w] && key[i + w] == want) w++;
                    int d = 1;
                    while (z + d < H)
                    {
                        int row = (z + d) * W + x;
                        bool ok = true;
                        for (int k = 0; k < w; k++) if (done[row + k] || key[row + k] != want) { ok = false; break; }
                        if (!ok) break;
                        d++;
                    }
                    for (int dz = 0; dz < d; dz++)
                        for (int k = 0; k < w; k++) done[(z + dz) * W + x + k] = true;
                    list.Add(new RectInt(x, z, w, d));
                }
            return list;
        }

        /// <summary>key가 0 이상인 칸(땅)이 음수인 칸(물)과 맞닿은 변을 이어서 y = 0 → bottom 옆면을 만든다 (물 쪽에서 보이는 방향)</summary>
        static Mesh EdgeMesh(int[] key, int W, int H, float bottom)
        {
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var t = new List<int>();
            bool Land(int x, int z) => x >= 0 && z >= 0 && x < W && z < H && key[z * W + x] >= 0;
            void Wall(float ax, float az, float bx, float bz)     // 물 쪽에서 봐 a = 왼쪽, b = 오른쪽
            {
                int i = v.Count;
                v.Add(new Vector3(ax, bottom, az)); v.Add(new Vector3(ax, 0f, az)); v.Add(new Vector3(bx, 0f, bz)); v.Add(new Vector3(bx, bottom, bz));
                float len = Mathf.Abs(bx - ax) + Mathf.Abs(bz - az);
                uv.Add(new Vector2(0, bottom)); uv.Add(new Vector2(0, 0)); uv.Add(new Vector2(len, 0)); uv.Add(new Vector2(len, bottom));
                t.Add(i); t.Add(i + 1); t.Add(i + 2); t.Add(i); t.Add(i + 2); t.Add(i + 3);
            }
            for (int z = 0; z < H; z++)
                for (int side = -1; side <= 1; side += 2)
                    for (int x = 0; x < W; x++)
                    {
                        if (!Land(x, z) || Land(x, z + side)) continue;
                        int x0 = x;
                        while (x < W && Land(x, z) && !Land(x, z + side)) x++;
                        if (side < 0) Wall(x0, z, x, z); else Wall(x, z + 1, x0, z + 1);
                    }
            for (int x = 0; x < W; x++)
                for (int side = -1; side <= 1; side += 2)
                    for (int z = 0; z < H; z++)
                    {
                        if (!Land(x, z) || Land(x + side, z)) continue;
                        int z0 = z;
                        while (z < H && Land(x, z) && !Land(x + side, z)) z++;
                        if (side < 0) Wall(x, z, x, z0); else Wall(x + 1, z0, x + 1, z);
                    }
            return Finish(v, uv, t);
        }

        static Mesh QuadMesh(List<RectInt> rects, float y)
        {
            var v = new List<Vector3>(rects.Count * 4); var uv = new List<Vector2>(rects.Count * 4); var t = new List<int>(rects.Count * 6);
            foreach (var r in rects)
            {
                int b = v.Count;
                v.Add(new Vector3(r.x, y, r.y)); v.Add(new Vector3(r.x, y, r.y + r.height));
                v.Add(new Vector3(r.x + r.width, y, r.y + r.height)); v.Add(new Vector3(r.x + r.width, y, r.y));
                uv.Add(new Vector2(r.x, r.y) * 0.25f); uv.Add(new Vector2(r.x, r.y + r.height) * 0.25f);
                uv.Add(new Vector2(r.x + r.width, r.y + r.height) * 0.25f); uv.Add(new Vector2(r.x + r.width, r.y) * 0.25f);
                t.Add(b); t.Add(b + 1); t.Add(b + 2); t.Add(b); t.Add(b + 2); t.Add(b + 3);
            }
            return Finish(v, uv, t);
        }

        static Mesh BoxMesh(List<RectInt> rects, float h)
        {
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var t = new List<int>();
            void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                int i = v.Count;
                v.Add(a); v.Add(b); v.Add(c); v.Add(d);
                uv.Add(new Vector2(0, 0)); uv.Add(new Vector2(0, 1)); uv.Add(new Vector2(1, 1)); uv.Add(new Vector2(1, 0));
                t.Add(i); t.Add(i + 1); t.Add(i + 2); t.Add(i); t.Add(i + 2); t.Add(i + 3);
            }
            foreach (var r in rects)
            {
                float x0 = r.x, x1 = r.x + r.width, z0 = r.y, z1 = r.y + r.height;
                Face(new Vector3(x0, h, z0), new Vector3(x0, h, z1), new Vector3(x1, h, z1), new Vector3(x1, h, z0));   // 윗면
                Face(new Vector3(x0, 0, z0), new Vector3(x0, h, z0), new Vector3(x1, h, z0), new Vector3(x1, 0, z0));   // -z
                Face(new Vector3(x1, 0, z1), new Vector3(x1, h, z1), new Vector3(x0, h, z1), new Vector3(x0, 0, z1));   // +z
                Face(new Vector3(x0, 0, z1), new Vector3(x0, h, z1), new Vector3(x0, h, z0), new Vector3(x0, 0, z0));   // -x
                Face(new Vector3(x1, 0, z0), new Vector3(x1, h, z0), new Vector3(x1, h, z1), new Vector3(x1, 0, z1));   // +x
            }
            return Finish(v, uv, t);
        }

        static Mesh Finish(List<Vector3> v, List<Vector2> uv, List<int> t)
        {
            var m = new Mesh { indexFormat = IndexFormat.UInt32 };
            m.SetVertices(v); m.SetUVs(0, uv); m.SetTriangles(t, 0);
            m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }

        static void MeshObject(Transform parent, string name, Mesh mesh, Material mat)
        {
            // 메시는 씬에 직접 저장 (미리보기 씬 전용. 다시 세우면 새로 만든다)
            mesh.name = name;
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.On;
            GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
        }
    }
}
