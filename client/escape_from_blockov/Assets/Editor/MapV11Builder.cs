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
    /// v11 맵 에셋 도구 (메뉴: Blockov/Map v11/...)
    ///  - 맵 데이터: 저장소 map/v11/out/ (bake_map.py 결과물: objects.json, ground.raw, height.raw, asset_types.json)
    ///  - 에셋은 대응표(Assets/MapAssets/MapAssetCatalog.asset)로 따로 뺀다. 에셋 교체 = 대응표의 프리팹 칸만 바꾸고 다시 세우기
    ///  1) Create Placeholder Assets: 종류별 임시 프리팹(Placeholders/&lt;type&gt;.prefab) + 대응표. 이미 진짜 에셋을 넣은 칸은 건드리지 않는다
    ///  2) Build Preview Scene: Assets/Scenes/MapV11Preview.unity에 바닥·물·절벽·오브젝트를 세운다 (높이 연출 포함, 확인용)
    ///  3) Apply to TestArena (v11 게임 적용, game-spec 22장): v11 BMP 판정 임포트(ObstacleMapImporter) + TestArena의 "MapV11"에
    ///     바닥·물·절벽·오브젝트를 128m 청크·재질별로 합친 메시로 세운다(Assets/Map/Generated/MapV11Chunks.asset). 셀 메시·바닥 판은 숨김.
    ///     게임 화면은 평평(높이 규칙 없음): 고지도 높이 0, 계단·경사로·진열대(WeaponRackManager)·파괴 가능 엄폐물(CoverManager)은 세우지 않는다
    /// </summary>
    public static class MapV11Builder
    {
        const string AssetRoot = "Assets/MapAssets";
        const string PlaceholderDir = AssetRoot + "/Placeholders";
        const string MaterialDir = AssetRoot + "/Materials";
        const string CatalogPath = AssetRoot + "/MapAssetCatalog.asset";
        const string ScenePath = "Assets/Scenes/MapV11Preview.unity";

        static string DataDir => Path.GetFullPath(Path.Combine(Application.dataPath, "../../../map/v11/out"));

        // ---- JSON 구조 (JsonUtility) ----
        [Serializable] class TypeInfo { public string type, name, fit, rot, note; public float ref_w = 4, ref_d = 4, height = 2; public int count; }
        [Serializable] class TypeFile { public string[] ground_materials; public TypeInfo[] types; }
        [Serializable] class MapObj { public string type, solid; public float x, z, rot, w, d; public int variant, hp; }
        [Serializable] class ObjFile { public string map; public int width, height; public float plateau_height = 5f; public string[] ground_materials; public MapObj[] objects; }

        ////////////////////////////////////////////////////////////////////
        // 1) 임시 에셋 + 대응표
        ////////////////////////////////////////////////////////////////////
        [MenuItem("Blockov/Map v11/Create Placeholder Assets", priority = 40)]
        public static void CreatePlaceholdersMenu() => Debug.Log(CreatePlaceholders());

        public static string CreatePlaceholders()
        {
            var path = Path.Combine(DataDir, "asset_types.json");
            if (!File.Exists(path)) return $"[MapV11] {path} 없음 → map/v11에서 bake_map.py 먼저 실행";
            var tf = JsonUtility.FromJson<TypeFile>(File.ReadAllText(path));
            EnsureFolder(AssetRoot); EnsureFolder(PlaceholderDir); EnsureFolder(MaterialDir);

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
                e.sampleHeight = t.type != "stairs" && t.type != "ramp" && t.type != "bridge";
                e.note = $"{t.name} · {t.note} (맵에 {t.count}개)";
                bool hasReal = false;
                if (e.prefabs != null)
                    foreach (var p in e.prefabs)
                        if (p != null && !AssetDatabase.GetAssetPath(p).StartsWith(PlaceholderDir)) hasReal = true;
                if (hasReal) { kept++; continue; }   // 진짜 에셋을 넣은 칸은 그대로
                var prefab = BuildPlaceholder(t);
                e.prefabs = new[] { prefab };
                made++;
            }
            // 바닥 재질
            var names = tf.ground_materials ?? Array.Empty<string>();
            foreach (var n in names)
            {
                var g = cat.ground.Find(x => x != null && x.name == n);
                if (g == null) { g = new MapAssetCatalog.GroundEntry { name = n }; cat.ground.Add(g); }
                if (g.material == null) g.material = Mat("Ground_" + n, GroundColor(n), n == "lake" || n == "sea" ? 0.8f : 0.05f);
            }
            if (cat.water == null) cat.water = Mat("Water", new Color(0.16f, 0.45f, 0.75f), 0.85f);
            if (cat.cliff == null) cat.cliff = Mat("Cliff", new Color(0.50f, 0.45f, 0.40f), 0.05f);
            EditorUtility.SetDirty(cat);
            AssetDatabase.SaveAssets();
            return $"[MapV11] 대응표 {CatalogPath}: 임시 프리팹 {made}개 생성, 진짜 에셋 칸 {kept}개 유지, 바닥 재질 {names.Length}개";
        }

        static GameObject BuildPlaceholder(TypeInfo t)
        {
            var root = new GameObject(t.type);
            float w = t.ref_w, d = t.ref_d, h = Mathf.Max(0.05f, t.height);
            string ty = t.type;
            if (ty.StartsWith("tree"))
            {
                // 상자만 쓴다 (나무·덤불 9천 개 → WebGL 정점 수를 줄이려고. 진짜 에셋으로 바꿀 때 LOD 권장)
                Part(root, PrimitiveType.Cube, new Vector3(0, h * 0.18f, 0), new Vector3(w * 0.14f, h * 0.36f, w * 0.14f), "Trunk", new Color(0.40f, 0.28f, 0.18f));
                bool pine = ty.Contains("pine");
                if (pine)
                {
                    Part(root, PrimitiveType.Cube, new Vector3(0, h * 0.5f, 0), new Vector3(w * 0.8f, h * 0.36f, w * 0.8f), "LeafPine", new Color(0.15f, 0.40f, 0.20f));
                    Part(root, PrimitiveType.Cube, new Vector3(0, h * 0.82f, 0), new Vector3(w * 0.45f, h * 0.36f, w * 0.45f), "LeafPine", new Color(0.15f, 0.40f, 0.20f));
                }
                else
                    Part(root, PrimitiveType.Cube, new Vector3(0, h * 0.64f, 0), new Vector3(w * 0.9f, h * 0.62f, w * 0.9f), "LeafRound", new Color(0.25f, 0.52f, 0.22f));
            }
            else if (ty == "bush")
                Part(root, PrimitiveType.Cube, new Vector3(0, h * 0.5f, 0), new Vector3(w * 0.85f, h, d * 0.85f), "Bush", new Color(0.30f, 0.50f, 0.22f));
            else if (ty.StartsWith("rock"))
                Part(root, PrimitiveType.Cube, new Vector3(0, h * 0.45f, 0), new Vector3(w * 0.9f, h * 0.9f, d * 0.8f), "Rock", new Color(0.52f, 0.51f, 0.49f));
            else if (ty == "tree_clump")
            {
                for (int k = 0; k < 3; k++)
                {
                    float a = k * 2.094f;
                    var o = new Vector3(Mathf.Cos(a) * w * 0.22f, 0, Mathf.Sin(a) * d * 0.22f);
                    Part(root, PrimitiveType.Cube, o + new Vector3(0, h * 0.18f, 0), new Vector3(0.5f, h * 0.36f, 0.5f), "Trunk", new Color(0.40f, 0.28f, 0.18f));
                    Part(root, PrimitiveType.Cube, o + new Vector3(0, h * 0.62f, 0), new Vector3(w * 0.45f, h * 0.55f, d * 0.45f), "LeafRound", new Color(0.22f, 0.48f, 0.22f));
                }
            }
            else if (ty == "capture_tower" || ty == "base_tower")
            {
                Part(root, PrimitiveType.Cube, new Vector3(0, 0.25f, 0), new Vector3(w, 0.5f, d), "TowerBase", new Color(0.55f, 0.57f, 0.62f));
                Part(root, PrimitiveType.Cube, new Vector3(0, h * 0.5f, 0), new Vector3(w * 0.25f, h, w * 0.25f), "TowerMast", new Color(0.25f, 0.30f, 0.45f));
                Part(root, PrimitiveType.Cube, new Vector3(0, h, 0), Vector3.one * w * 0.3f, "TowerLight", new Color(0.35f, 0.55f, 1.0f));
            }
            else if (ty == "stairs" || ty == "ramp")
            {
                // 로컬 +Z(바깥) 쪽이 지면, -Z(고지 안쪽) 쪽이 높이 h. 판 하나를 기울여 만든다
                float len = Mathf.Sqrt(d * d + h * h), ang = Mathf.Atan2(h, d) * Mathf.Rad2Deg;
                var p = Part(root, PrimitiveType.Cube, new Vector3(0, h * 0.5f, 0), new Vector3(w, 0.3f, len), "Slope", ty == "stairs" ? new Color(0.78f, 0.74f, 0.66f) : new Color(0.60f, 0.60f, 0.62f));
                p.transform.localRotation = Quaternion.Euler(ang, 0, 0);
            }
            else if (ty == "bridge")
            {
                Part(root, PrimitiveType.Cube, new Vector3(0, 0.3f, 0), new Vector3(w, 0.4f, d), "Deck", new Color(0.55f, 0.52f, 0.48f));
                Part(root, PrimitiveType.Cube, new Vector3(-w * 0.5f + 0.1f, 0.85f, 0), new Vector3(0.2f, 0.7f, d), "Rail", new Color(0.35f, 0.35f, 0.38f));
                Part(root, PrimitiveType.Cube, new Vector3(w * 0.5f - 0.1f, 0.85f, 0), new Vector3(0.2f, 0.7f, d), "Rail", new Color(0.35f, 0.35f, 0.38f));
            }
            else if (ty.StartsWith("house") || ty == "shed" || ty == "ruin" || ty.StartsWith("base_hq") || ty.StartsWith("base_barracks"))
            {
                var body = ty == "ruin" ? new Color(0.50f, 0.46f, 0.42f) : ty.StartsWith("base") ? new Color(0.45f, 0.50f, 0.62f) : new Color(0.80f, 0.74f, 0.64f);
                Part(root, PrimitiveType.Cube, new Vector3(0, h * 0.45f, 0), new Vector3(w, h * 0.9f, d), "Body", body);
                if (ty != "ruin")
                    Part(root, PrimitiveType.Cube, new Vector3(0, h * 0.95f, 0), new Vector3(w + 0.4f, h * 0.1f, d + 0.4f), "Roof", new Color(0.55f, 0.28f, 0.22f));
            }
            else
            {
                Color c = ty.StartsWith("container") ? new Color(0.20f, 0.42f, 0.66f)
                        : ty == "concrete_wall" || ty == "wall_post" || ty == "base_wall" ? new Color(0.78f, 0.78f, 0.76f)
                        : ty == "crate" ? new Color(0.62f, 0.42f, 0.22f)
                        : ty == "sandbag" || ty == "material_pile" ? new Color(0.72f, 0.64f, 0.46f)
                        : ty == "barricade" ? new Color(0.85f, 0.70f, 0.20f)
                        : ty.Contains("wreck") ? new Color(0.45f, 0.30f, 0.26f)
                        : ty == "base_helipad" ? new Color(0.40f, 0.42f, 0.46f)
                        : ty == "weapon_rack" ? new Color(0.85f, 0.78f, 0.25f)
                        : new Color(1f, 0f, 1f);   // 모르는 종류 = 분홍 (대응표에서 바로 눈에 띄게)
                Part(root, PrimitiveType.Cube, new Vector3(0, h * 0.5f, 0), new Vector3(w, h, d), "Box", c);
            }
            var path = $"{PlaceholderDir}/{t.type}.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
            UnityEngine.Object.DestroyImmediate(root);
            return prefab;
        }

        static GameObject Part(GameObject root, PrimitiveType prim, Vector3 pos, Vector3 scale, string matName, Color color)
        {
            var go = GameObject.CreatePrimitive(prim);
            go.name = matName;
            var col = go.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.DestroyImmediate(col);   // 판정은 서버 BMP·ObstacleMap이 담당
            go.transform.SetParent(root.transform, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = Mat($"PH_{matName}_{ColorUtility.ToHtmlStringRGB(color)}", color, 0.1f);   // 색마다 머티리얼 하나
            return go;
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
        [MenuItem("Blockov/Map v11/Build Preview Scene", priority = 41)]
        public static void BuildPreviewMenu() => Debug.Log(BuildPreview());

        public static string BuildPreview()
        {
            var cat = AssetDatabase.LoadAssetAtPath<MapAssetCatalog>(CatalogPath);
            if (cat == null) return "[MapV11] 대응표 없음 → Create Placeholder Assets 먼저";
            var objPath = Path.Combine(DataDir, "objects.json");
            if (!File.Exists(objPath)) return $"[MapV11] {objPath} 없음";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var of = JsonUtility.FromJson<ObjFile>(File.ReadAllText(objPath));
            int W = of.width, H = of.height;
            float ph = of.plateau_height;
            var groundIdx = ReadRaw(Path.Combine(DataDir, "ground.raw"), W, H);
            var height = ReadRaw(Path.Combine(DataDir, "height.raw"), W, H);
            if (groundIdx == null || height == null) return "[MapV11] ground.raw / height.raw 읽기 실패 (bake_map.py 다시 실행)";
            string[] gnames = of.ground_materials ?? Array.Empty<string>();

            EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var root = new GameObject("MapV11");

            // 물: 맵보다 넓은 판 하나 (바다·호수 칸은 바닥을 만들지 않아 물이 보인다)
            var water = GameObject.CreatePrimitive(PrimitiveType.Plane);
            UnityEngine.Object.DestroyImmediate(water.GetComponent<Collider>());
            water.name = "Water";
            water.transform.SetParent(root.transform, false);
            water.transform.position = new Vector3(W * 0.5f, -0.15f, H * 0.5f);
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
        // 3) 게임 씬(TestArena)에 적용 (v11, game-spec 22장)
        ////////////////////////////////////////////////////////////////////
        public const string ArenaRootName = "MapV11";
        const string ArenaMeshPath = "Assets/Map/Generated/MapV11Chunks.asset";
        const int ArenaChunk = 128;
        static readonly HashSet<string> ArenaSkipTypes = new HashSet<string> { "weapon_rack", "stairs", "ramp" };

        [MenuItem("Blockov/Map v11/Apply to TestArena (game)", priority = 42)]
        public static void ApplyToArenaMenu() => Debug.Log(ApplyToArena());

        public static string ApplyToArena()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var log = new System.Text.StringBuilder();
            var cat = AssetDatabase.LoadAssetAtPath<MapAssetCatalog>(CatalogPath);
            if (cat == null) { log.Append(CreatePlaceholders()).Append(" | "); cat = AssetDatabase.LoadAssetAtPath<MapAssetCatalog>(CatalogPath); }
            if (cat == null) return log + "[MapV11] 대응표를 만들지 못함";
            var objPath = Path.Combine(DataDir, "objects.json");
            if (!File.Exists(objPath)) return log + $"[MapV11] {objPath} 없음 → map/v11에서 bake_map.py 실행";

            // 1) 판정: v11 BMP → Resources/Map/obstacle_map.bytes · Covers · 섹터 격자 (TestArena를 연다)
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
            water.transform.position = new Vector3(W * 0.5f, -0.15f, H * 0.5f);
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
