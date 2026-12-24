using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Blockov.EditorTools
{
    /// <summary>
    /// 펭귄 무기 자세 점검 (2026-12-23): 실제 컨트롤러(PenguinAnimator)를 에디터에서 돌려 무기 묶음마다 그림 한 장과 숫자를 남긴다.
    ///  - Temp/pose_(묶음).png: 줄 = 정면·왼쪽 옆·왼쪽 앞·위, 칸 = 들기·조준 대기·걷기 앞·뒤·좌·우·발사 반동·점프
    ///  - Temp/pose_throw.png: 투척 준비·던지기, Temp/pose_swap.png: 무기 교체
    ///  - Temp/pose_walk.png: 8방향 걷기 한 바퀴 (총 없이)
    ///  - Temp/pose_metrics.txt: 골반·가슴·머리의 좌우 틀어짐(yaw)·앞뒤 기울기(pitch)·옆 기울기(roll), 양손과 총 사이 거리
    ///     SWEEP 줄 = 걷기 8방향 한 바퀴·들기↔조준·무기 교체 중간·점프에서 가장 나쁜 값 (gap = 왼손과 총 사이 m)
    /// 메뉴 Blockov/Character/Check Weapon Poses
    /// </summary>
    [InitializeOnLoad]
    public static class PenguinPoseSheet
    {
        const string Dir = "Assets/Resources/Characters/Penguin";
        const string Metrics = "Temp/pose_metrics.txt";
        static readonly string[] Names = { "Rifle", "Pistol", "Launcher", "MG" };
        static readonly string[] Params = { "WRifle", "WPistol", "WLauncher", "WMG" };
        static readonly string[] Fires = { "Fire", "Fire_Pistol", "Fire_Launcher", "Fire_MG" };
        static readonly string[] Cols = { "Idle", "Aim", "WalkF", "WalkB", "WalkL", "WalkR", "Fire", "Jump" };
        /// <summary>총 상자 크기 (CharacterView.UpdateWeaponVisual)</summary>
        static readonly Vector3[] Guns = { new Vector3(0.16f, 0.16f, 1.3f), new Vector3(0.18f, 0.18f, 0.9f), new Vector3(0.3f, 0.3f, 1.0f), new Vector3(0.3f, 0.28f, 1.35f) };


        const string Request = "Temp/pose_check.request", Pending = "Temp/pose_check.pending"; //TMP
        static double s_next; //TMP
        static PenguinPoseSheet() { EditorApplication.update += Tick; } //TMP
        static void Tick() { if (EditorApplication.timeSinceStartup < s_next) return; s_next = EditorApplication.timeSinceStartup + 1.0; if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return; if (File.Exists(Request)) { File.Delete(Request); File.WriteAllText(Pending, ""); AssetDatabase.Refresh(); s_next = EditorApplication.timeSinceStartup + 3.0; return; } if (File.Exists(Pending)) { File.Delete(Pending); Render(); } } //TMP

        static string Ang(Quaternion bind, Quaternion now)
        {
            var d = now * Quaternion.Inverse(bind);
            Vector3 f = d * Vector3.forward, u = d * Vector3.up, r = d * Vector3.right;
            float yaw = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            float pitch = Mathf.Asin(Mathf.Clamp(-f.y, -1, 1)) * Mathf.Rad2Deg;     // + = 앞으로 숙임
            float roll = Mathf.Asin(Mathf.Clamp(r.y, -1, 1)) * Mathf.Rad2Deg;       // + = 왼쪽으로 기울어짐
            return $"y{yaw:F0}/p{pitch:F0}/r{roll:F0}";
        }

        /// <summary>
        /// 걷기 8방향 한 바퀴, 들기 ↔ 조준 중간, 무기 교체 중간, 점프를 훑어 가장 나쁜 값을 적는다.
        /// plant = 바닥에 닿은 발이 몸 기준으로 흘러가는 방향 (이동 방향의 반대여야 맞다)
        /// </summary>
        static void Sweep(GameObject prefab, RuntimeAnimatorController ctrl, StringBuilder log)
        {
            var go = (GameObject)Object.Instantiate(prefab);
            go.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                go.transform.localScale = Vector3.one * 1.9f;
                var smr = go.GetComponentInChildren<SkinnedMeshRenderer>();
                Transform B(string n) => go.GetComponentsInChildren<Transform>().First(x => x.name.EndsWith(":" + n) || x.name == n);
                Transform chest = B("Spine2"), hips = B("Hips"), head = B("Head"), rh = B("RightHand"), lh = B("LeftHand"), lf = B("LeftFoot"), rf = B("RightFoot");
                Quaternion cb = chest.rotation, hb = hips.rotation, eb = head.rotation;
                var a = go.GetComponentInChildren<Animator>();
                a.runtimeAnimatorController = ctrl; a.applyRootMotion = false; a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                var mesh = new UnityEngine.Mesh();
                Vector3 E(Quaternion bind, Quaternion now)
                {
                    var d = now * Quaternion.Inverse(bind); Vector3 f = d * Vector3.forward, r = d * Vector3.right;
                    return new Vector3(Mathf.Asin(Mathf.Clamp(-f.y, -1, 1)), Mathf.Atan2(f.x, f.z), Mathf.Asin(Mathf.Clamp(r.y, -1, 1))) * Mathf.Rad2Deg;
                }
                Vector3 Abs(Vector3 m, Vector3 e) => new Vector3(Mathf.Max(m.x, Mathf.Abs(e.x)), Mathf.Max(m.y, Mathf.Abs(e.y)), Mathf.Max(m.z, Mathf.Abs(e.z)));
                void Case(string name, int g0, int g1, float mix, float aim, float mx, float mz, float low, string play = null)
                {
                    a.Rebind();
                    for (int k = 0; k < Params.Length; k++) a.SetFloat(Params[k], (k == g0 ? 1f - mix : 0f) + (k == g1 ? mix : 0f));
                    a.SetFloat("AimBlend", aim); a.SetFloat("MoveSpeed", 1f); a.SetFloat("MoveX", mx); a.SetFloat("MoveZ", mz);
                    a.Update(0f);
                    if (play != null) { a.Play(play, 0, 0f); a.Update(0f); }
                    float gap = 0, gmin = 9, gmax = -9, jerk = 0; Vector3 c = Vector3.zero, h = Vector3.zero, e = Vector3.zero, plant = Vector3.zero;
                    Vector3 pl = lf.position, pr = rf.position, ph = head.position;
                    var size = Vector3.Lerp(Guns[g0], Guns[g1], mix);
                    // 걷기는 정확히 한 바퀴 (그래야 plant가 치우치지 않는다)
                    float step = name.StartsWith("walk") ? a.GetCurrentAnimatorStateInfo(0).length / 40f : 1f / 30f;
                    for (int i = 0; i < 40; i++)
                    {
                        a.Update(step);
                        var rot = Quaternion.Euler(low, 0, 0);
                        var q = Quaternion.Inverse(rot) * (lh.position - rh.position) - new Vector3(0, 0, size.z * Blockov.Game.CharacterModel.GunHold);
                        var b = size * 0.5f;
                        gap = Mathf.Max(gap, new Vector3(Mathf.Max(0, Mathf.Abs(q.x) - b.x), Mathf.Max(0, Mathf.Abs(q.y) - b.y), Mathf.Max(0, Mathf.Abs(q.z) - b.z)).magnitude);
                        c = Abs(c, E(cb, chest.rotation)); h = Abs(h, E(hb, hips.rotation)); e = Abs(e, E(eb, head.rotation));
                        smr.BakeMesh(mesh, true);
                        float lo = 9; foreach (var v in mesh.vertices) lo = Mathf.Min(lo, smr.transform.TransformPoint(v).y);
                        gmin = Mathf.Min(gmin, lo); gmax = Mathf.Max(gmax, lo);
                        plant += lf.position.y < rf.position.y ? lf.position - pl : rf.position - pr;
                        jerk = Mathf.Max(jerk, (head.position - ph).magnitude);
                        pl = lf.position; pr = rf.position; ph = head.position;
                    }
                    log.AppendLine($"SWEEP {Names[g0],-8} {name,-14} gap {gap:F2} | chest p{c.x:F0} y{c.y:F0} r{c.z:F0} hips p{h.x:F0} y{h.y:F0} r{h.z:F0} head p{e.x:F0} y{e.y:F0} r{e.z:F0} | ground {gmin:F2}~{gmax:F2} headstep {jerk:F3} plant ({plant.x:F2},{plant.z:F2})");
                }
                for (int g = 0; g < Names.Length; g++)
                {
                    float low = Blockov.Game.CharacterModel.LowPitch[g];
                    Case("idle", g, g, 0, 0, 0, 0, low);
                    Case("idle-aim 50%", g, g, 0, 0.5f, 0, 0, low * 0.5f);
                    Case("aim", g, g, 0, 1, 0, 0, 0);
                    foreach (var (n, x, z) in new[] { ("F", 0f, 1f), ("B", 0f, -1f), ("L", -1f, 0f), ("R", 1f, 0f), ("FL", -0.7f, 0.7f), ("FR", 0.7f, 0.7f), ("BL", -0.7f, -0.7f), ("BR", 0.7f, -0.7f), ("half F", 0f, 0.5f), ("F-FL", -0.38f, 0.92f), ("L-BL", -0.92f, -0.38f), ("R-FR", 0.92f, 0.38f) })
                        Case("walk " + n, g, g, 0, 1, x, z, 0);
                    Case("swap 50%", g, (g + 1) % 4, 0.5f, 1, 0, 0, 0);
                    Case("walk F swap", g, (g + 1) % 4, 0.5f, 1, 0, 1, 0);
                    Case("walk L swap", g, (g + 1) % 4, 0.5f, 1, -1, 0, 0);
                    Case("jump", g, g, 0, 1, 0, 0, 0, "Jump");
                }
                Object.DestroyImmediate(mesh);
            }
            finally { Object.DestroyImmediate(go); }
        }

        /// <summary>Temp/pose_throw.png: 줄 = 오른쪽 앞·오른쪽 옆·위, 칸 = 준비 0·0.1·0.2·0.4초, 던지기 0·0.04·0.08(손 놓음)·0.12·0.2·0.3·0.4·0.55초</summary>
        static void ThrowStrip(GameObject prefab, Material mat, RuntimeAnimatorController ctrl, StringBuilder log)
        {
            const int S = 170;
            float[] ready = { 0f, 0.1f, 0.2f, 0.4f }, thr = { 0f, 0.04f, 0.08f, 0.12f, 0.2f, 0.3f, 0.4f, 0.55f };
            Vector3[] views = { new Vector3(0.8f, 0.3f, 0.9f), new Vector3(1, 0.1f, 0), new Vector3(0, 1, 0.02f) };
            int cols = ready.Length + thr.Length;
            var sheet = new Texture2D(S * cols, S * views.Length, TextureFormat.RGB24, false);
            for (int c = 0; c < cols; c++)
            {
                var pos = new Vector3(7000 + c * 50, 0, 6800);
                var go = (GameObject)Object.Instantiate(prefab); go.hideFlags = HideFlags.HideAndDontSave;
                var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere); ball.hideFlags = HideFlags.HideAndDontSave;
                try
                {
                    go.transform.position = pos; go.transform.localScale = Vector3.one * 1.9f;
                    if (mat != null) go.GetComponentInChildren<SkinnedMeshRenderer>().sharedMaterial = mat;
                    Transform T(string n) => go.GetComponentsInChildren<Transform>().First(x => x.name.EndsWith(":" + n) || x.name == n);
                    var cb = T("Spine2").rotation; var hb = T("Head").rotation;
                    var a = go.GetComponentInChildren<Animator>();
                    a.runtimeAnimatorController = ctrl; a.applyRootMotion = false; a.cullingMode = AnimatorCullingMode.AlwaysAnimate; a.Rebind();
                    for (int k = 0; k < Params.Length; k++) a.SetFloat(Params[k], k == 1 ? 1f : 0f);
                    a.SetFloat("AimBlend", 1f); a.SetFloat("MoveSpeed", 1f); a.Update(0f);
                    void Run(float t) { for (; t > 1e-4f; t -= 0.02f) a.Update(Mathf.Min(0.02f, t)); }
                    a.CrossFadeInFixedTime("ThrowReady", 0.1f, 3, 0f); a.Update(0f);
                    if (c < ready.Length) Run(ready[c]);
                    else { Run(0.5f); a.CrossFadeInFixedTime("Throw", 0.04f, 3, 0f); a.Update(0f); Run(thr[c - ready.Length]); }
                    ball.transform.localScale = Vector3.one * (c < ready.Length + 3 ? 0.32f : 0f);
                    ball.transform.position = T("RightHand").position;
                    log.AppendLine($"THROW {c,2} RH {(T("RightHand").position - pos).ToString("F2")} RArm {(T("RightArm").position - pos).ToString("F2")} LH {(T("LeftHand").position - pos).ToString("F2")} chest {Ang(cb, T("Spine2").rotation)} head {Ang(hb, T("Head").rotation)}");
                    for (int v = 0; v < views.Length; v++)
                    {
                        var camGo = new GameObject("PoseCam") { hideFlags = HideFlags.HideAndDontSave };
                        var cam = camGo.AddComponent<Camera>();
                        cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.62f, 0.74f, 0.86f); cam.fieldOfView = 26f;
                        var look = pos + new Vector3(0, 1f, 0);
                        cam.transform.position = look + views[v].normalized * 5.6f; cam.transform.LookAt(look, v == 2 ? Vector3.forward : Vector3.up);
                        var rt = RenderTexture.GetTemporary(S, S, 24);
                        cam.targetTexture = rt; cam.Render();
                        var prev = RenderTexture.active; RenderTexture.active = rt;
                        sheet.ReadPixels(new Rect(0, 0, S, S), c * S, (views.Length - 1 - v) * S);
                        RenderTexture.active = prev; cam.targetTexture = null; RenderTexture.ReleaseTemporary(rt);
                        Object.DestroyImmediate(camGo);
                    }
                }
                finally { Object.DestroyImmediate(go); Object.DestroyImmediate(ball); }
            }
            sheet.Apply();
            File.WriteAllBytes("Temp/pose_throw.png", sheet.EncodeToPNG());
            Object.DestroyImmediate(sheet);
        }

        /// <summary>Temp/pose_swap.png: 줄 = 소총 → 권총·권총 → 기관총 (오른쪽 앞, 옆), 칸 = 0.4초 교체를 내린 정도로 (내림 0·¼·½·¾·1, 올림 1·¾·½·¼·0)</summary>
        static void SwapStrip(GameObject prefab, Material mat, RuntimeAnimatorController ctrl, StringBuilder log)
        {
            const int S = 200;
            float[] raw = { 0f, 0.25f, 0.5f, 0.75f, 1f, 1f, 0.75f, 0.5f, 0.25f, 0f };
            var pairs = new[] { (0, 1), (1, 3) };
            Vector3[] views = { new Vector3(-0.8f, 0.3f, 0.9f), new Vector3(1, 0.1f, 0) };
            var sheet = new Texture2D(S * raw.Length, S * pairs.Length * views.Length, TextureFormat.RGB24, false);
            var gunMat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { hideFlags = HideFlags.HideAndDontSave };
            gunMat.color = new Color(0.9f, 0.45f, 0.1f);
            for (int r = 0; r < pairs.Length; r++)
            for (int c = 0; c < raw.Length; c++)
            {
                int g = c < 5 ? pairs[r].Item1 : pairs[r].Item2;
                var pos = new Vector3(7000 + c * 50, 0, 6600 + r * 50);
                var go = (GameObject)Object.Instantiate(prefab); go.hideFlags = HideFlags.HideAndDontSave;
                var gun = GameObject.CreatePrimitive(PrimitiveType.Cube); gun.hideFlags = HideFlags.HideAndDontSave;
                try
                {
                    go.transform.position = pos; go.transform.localScale = Vector3.one * 1.9f;
                    if (mat != null) go.GetComponentInChildren<SkinnedMeshRenderer>().sharedMaterial = mat;
                    Transform T(string n) => go.GetComponentsInChildren<Transform>().First(x => x.name.EndsWith(":" + n) || x.name == n);
                    var cb = T("Spine2").rotation;
                    var a = go.GetComponentInChildren<Animator>();
                    a.runtimeAnimatorController = ctrl; a.applyRootMotion = false; a.cullingMode = AnimatorCullingMode.AlwaysAnimate; a.Rebind();
                    for (int k = 0; k < Params.Length; k++) a.SetFloat(Params[k], k == g ? 1f : 0f);
                    float w = Mathf.SmoothStep(0f, 1f, raw[c]);
                    a.SetFloat("AimBlend", 1f); a.SetFloat("MoveSpeed", 1f); a.Play("Stow_" + Names[g], 1, 0f); a.SetLayerWeight(1, w); a.Update(0f); a.Update(0.02f);
                    var rh = T("RightHand").position; var lh = T("LeftHand").position;
                    var dir = Vector3.Slerp(Vector3.forward, Quaternion.Euler(Blockov.Game.CharacterModel.StowPitch, 0, 0) * Vector3.forward, w);
                    var size = Guns[g]; size.z *= Mathf.Lerp(1f, Blockov.Game.CharacterModel.StowScale, w);
                    gun.GetComponent<Renderer>().sharedMaterial = gunMat;
                    gun.transform.localScale = size;
                    gun.transform.SetPositionAndRotation(rh + dir * (size.z * Blockov.Game.CharacterModel.GunHold), Quaternion.LookRotation(dir, Vector3.up));
                    var q = Quaternion.Inverse(gun.transform.rotation) * (lh - gun.transform.position); var h = size * 0.5f;
                    float gap = new Vector3(Mathf.Max(0, Mathf.Abs(q.x) - h.x), Mathf.Max(0, Mathf.Abs(q.y) - h.y), Mathf.Max(0, Mathf.Abs(q.z) - h.z)).magnitude;
                    log.AppendLine($"SWAP {Names[g],-8} w{w:F2} gap {gap:F2} RH {(rh - pos).ToString("F2")} LH {(lh - pos).ToString("F2")} chest {Ang(cb, T("Spine2").rotation)}");
                    for (int v = 0; v < views.Length; v++)
                    {
                        var camGo = new GameObject("PoseCam") { hideFlags = HideFlags.HideAndDontSave };
                        var cam = camGo.AddComponent<Camera>();
                        cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.62f, 0.74f, 0.86f); cam.fieldOfView = 26f;
                        var look = pos + new Vector3(0, 0.95f, 0.15f);
                        cam.transform.position = look + views[v].normalized * 5.4f; cam.transform.LookAt(look);
                        var rt = RenderTexture.GetTemporary(S, S, 24);
                        cam.targetTexture = rt; cam.Render();
                        var prev = RenderTexture.active; RenderTexture.active = rt;
                        sheet.ReadPixels(new Rect(0, 0, S, S), c * S, (pairs.Length * views.Length - 1 - (r * views.Length + v)) * S);
                        RenderTexture.active = prev; cam.targetTexture = null; RenderTexture.ReleaseTemporary(rt);
                        Object.DestroyImmediate(camGo);
                    }
                }
                finally { Object.DestroyImmediate(go); Object.DestroyImmediate(gun); }
            }
            sheet.Apply();
            File.WriteAllBytes("Temp/pose_swap.png", sheet.EncodeToPNG());
            Object.DestroyImmediate(sheet); Object.DestroyImmediate(gunMat);
        }

        /// <summary>Temp/pose_walk.png: 줄 = 8방향(앞·뒤·좌·우·대각선), 칸 = 한 바퀴를 8등분 (왼쪽 8칸 소총, 오른쪽 8칸 권총). 앞에서 봄 → 펭귄의 왼쪽 = 그림 오른쪽</summary>
        static void WalkStrip(GameObject prefab, Material mat, RuntimeAnimatorController ctrl)
        {
            const int S = 130;
            var dirs = new[] { (0f, 1f), (0f, -1f), (-1f, 0f), (1f, 0f), (-0.7f, 0.7f), (0.7f, 0.7f), (-0.7f, -0.7f), (0.7f, -0.7f) };
            var sheet = new Texture2D(S * 16, S * dirs.Length, TextureFormat.RGB24, false);
            var go = (GameObject)Object.Instantiate(prefab); go.hideFlags = HideFlags.HideAndDontSave;
            var camGo = new GameObject("PoseCam") { hideFlags = HideFlags.HideAndDontSave };
            var meshGo = new GameObject("PoseMesh") { hideFlags = HideFlags.HideAndDontSave };
            var baked = new UnityEngine.Mesh();
            try
            {
                var pos = new Vector3(7000, 0, 6900);
                go.transform.position = pos; go.transform.localScale = Vector3.one * 1.9f;
                if (mat != null) go.GetComponentInChildren<SkinnedMeshRenderer>().sharedMaterial = mat;
                // 에디터에서 한 틱에 여러 번 그리면 스킨이 처음 자세로 남는다 → 칸마다 메시로 구워 그린다
                var smr = go.GetComponentInChildren<SkinnedMeshRenderer>(); smr.enabled = false;
                var mf = meshGo.AddComponent<MeshFilter>(); mf.sharedMesh = baked;
                meshGo.AddComponent<MeshRenderer>().sharedMaterial = mat != null ? mat : smr.sharedMaterial;
                var a = go.GetComponentInChildren<Animator>();
                a.runtimeAnimatorController = ctrl; a.applyRootMotion = false; a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                var cam = camGo.AddComponent<Camera>();
                cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.62f, 0.74f, 0.86f); cam.fieldOfView = 22f;
                var look = pos + new Vector3(0, 0.95f, 0);
                cam.transform.position = look + new Vector3(0.45f, 0.35f, 1f).normalized * 5.6f; cam.transform.LookAt(look);
                for (int g = 0; g < 2; g++)
                for (int d = 0; d < dirs.Length; d++)
                {
                    a.Rebind();
                    for (int k = 0; k < Params.Length; k++) a.SetFloat(Params[k], k == g ? 1f : 0f);
                    a.SetFloat("AimBlend", 1f); a.SetFloat("MoveSpeed", 1f); a.SetFloat("MoveX", dirs[d].Item1); a.SetFloat("MoveZ", dirs[d].Item2);
                    a.Update(0f);
                    float len = a.GetCurrentAnimatorStateInfo(0).length;
                    for (int i = 0; i < 8; i++)
                    {
                        smr.BakeMesh(baked, true); mf.transform.SetPositionAndRotation(smr.transform.position, smr.transform.rotation); mf.transform.localScale = smr.transform.lossyScale;
                        var rt = RenderTexture.GetTemporary(S, S, 24);
                        cam.targetTexture = rt; cam.Render();
                        var prev = RenderTexture.active; RenderTexture.active = rt;
                        sheet.ReadPixels(new Rect(0, 0, S, S), (g * 8 + i) * S, (dirs.Length - 1 - d) * S);
                        RenderTexture.active = prev; cam.targetTexture = null; RenderTexture.ReleaseTemporary(rt);
                        a.Update(len / 8f);
                    }
                }
                sheet.Apply();
                File.WriteAllBytes("Temp/pose_walk.png", sheet.EncodeToPNG());
            }
            finally { Object.DestroyImmediate(sheet); Object.DestroyImmediate(go); Object.DestroyImmediate(camGo); Object.DestroyImmediate(meshGo); Object.DestroyImmediate(baked); }
        }

        [MenuItem("Blockov/Character/Check Weapon Poses", priority = 61)]
        public static void Render()
        {
            var log = new StringBuilder();
            var made = new List<Object>();
            try
            {
                log.AppendLine(PenguinAnimatorBuilder.Build());
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Dir + "/Penguin.fbx");
                var mat = AssetDatabase.LoadAssetAtPath<Material>(Dir + "/Penguin_Mat.mat");
                var ctrl = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(Dir + "/PenguinAnimator.controller");
                const int S = 230;
                var lightGo = new GameObject("PoseLight") { hideFlags = HideFlags.HideAndDontSave };
                made.Add(lightGo);
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional; light.intensity = 1.2f;
                lightGo.transform.rotation = Quaternion.Euler(45, 160, 0);
                var gunMat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { hideFlags = HideFlags.HideAndDontSave };
                gunMat.color = new Color(0.9f, 0.45f, 0.1f);
                made.Add(gunMat);

                Vector3[] views = { new Vector3(0, 0.1f, 1), new Vector3(-1, 0.1f, 0), new Vector3(-0.75f, 0.35f, 0.9f), new Vector3(0, 1, 0.02f) };
                for (int gi = 0; gi < Names.Length; gi++)
                {
                    var sheet = new Texture2D(S * Cols.Length, S * views.Length, TextureFormat.RGB24, false);
                    for (int col = 0; col < Cols.Length; col++)
                    {
                        var pos = new Vector3(7000 + col * 50, 0, 7000 + gi * 50);
                        var go = (GameObject)Object.Instantiate(prefab);
                        go.hideFlags = HideFlags.HideAndDontSave;
                        made.Add(go);
                        var smr = go.GetComponentInChildren<SkinnedMeshRenderer>();
                        if (mat != null) smr.sharedMaterial = mat;
                        Transform Bone(string n) => go.GetComponentsInChildren<Transform>().First(x => x.name.EndsWith(":" + n) || x.name == n);
                        go.transform.SetPositionAndRotation(pos, Quaternion.identity);
                        go.transform.localScale = Vector3.one * 1.9f;
                        var bones = new[] { "Hips", "Spine2", "Head" }.Select(Bone).ToArray();
                        var bind = bones.Select(b => b.rotation).ToArray();
                        if (gi == 0 && col == 0)
                        {
                            log.AppendLine("bind (모델 앞 = +z 이어야 함)");
                            foreach (var n in new[] { "Hips", "Spine2", "Head", "LeftArm", "LeftForeArm", "LeftHand", "RightArm", "RightForeArm", "RightHand", "LeftFoot", "LeftToeBase" })
                                log.AppendLine($"  {n} {(Bone(n).position - pos).ToString("F2")}");
                        }
                        var a = go.GetComponentInChildren<Animator>();
                        a.runtimeAnimatorController = ctrl;
                        a.applyRootMotion = false;
                        a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                        a.Rebind();
                        for (int k = 0; k < Params.Length; k++) a.SetFloat(Params[k], k == gi ? 1f : 0f);
                        a.SetFloat("AimBlend", col == 0 ? 0f : 1f);
                        a.SetFloat("MoveSpeed", 1f);
                        a.SetFloat("MoveX", col == 4 ? -1f : col == 5 ? 1f : 0f);
                        a.SetFloat("MoveZ", col == 2 ? 1f : col == 3 ? -1f : 0f);
                        a.Update(0f);
                        for (int f = 0; f < 6; f++) a.Update(0.05f);
                        if (col == 6) { a.Play(Fires[gi], 2, 0f); a.Update(0f); a.Update(0.08f); }

                        if (col == 7) { a.Play("Jump", 0, 0f); a.Update(0f); a.Update(0.42f); }
                        Transform rhT = Bone("RightHand"), lhT = Bone("LeftHand");
                        var rh = rhT.position; var lh = lhT.position;
                        var gdir = Vector3.forward;
                        if (col == 0) gdir = Quaternion.Euler(Blockov.Game.CharacterModel.LowPitch[gi], 0, 0) * gdir;
                        var gun = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        gun.hideFlags = HideFlags.HideAndDontSave;
                        made.Add(gun);
                        gun.GetComponent<Renderer>().sharedMaterial = gunMat;
                        gun.transform.localScale = Guns[gi];
                        gun.transform.SetPositionAndRotation(rh + gdir * (Guns[gi].z * Blockov.Game.CharacterModel.GunHold), Quaternion.LookRotation(gdir, Vector3.up));

                        // 총 상자 표면까지 거리 (0 = 닿음)
                        float Dist(Vector3 p)
                        {
                            var q = Quaternion.Inverse(gun.transform.rotation) * (p - gun.transform.position);
                            var h = Guns[gi] * 0.5f;
                            return new Vector3(Mathf.Max(0, Mathf.Abs(q.x) - h.x), Mathf.Max(0, Mathf.Abs(q.y) - h.y), Mathf.Max(0, Mathf.Abs(q.z) - h.z)).magnitude;
                        }
                        // 날개 끝 메시: 손 뼈가 가장 센 정점들
                        var baked = new UnityEngine.Mesh();
                        smr.BakeMesh(baked, true);
                        float ground = 99f; var bw = smr.sharedMesh.boneWeights; var sb = smr.bones; var vs = baked.vertices;
                        float meshDist = 99f, belly = -99f;
                        for (int v = 0; v < vs.Length; v++)
                        {
                            var w = smr.transform.TransformPoint(vs[v]);
                            ground = Mathf.Min(ground, w.y); string bn = sb[bw[v].boneIndex0].name;
                            if (bn.Contains("LeftHand") || bn.Contains("LeftForeArm")) meshDist = Mathf.Min(meshDist, Dist(w));
                            if (bn.Contains("Spine") && Mathf.Abs(w.y - rh.y) < 0.15f) belly = Mathf.Max(belly, w.z - pos.z);
                        }
                        Object.DestroyImmediate(baked);
                        log.AppendLine($"{Names[gi],-8} {Cols[col],-5} hips {Ang(bind[0], bones[0].rotation)} chest {Ang(bind[1], bones[1].rotation)} head {Ang(bind[2], bones[2].rotation)}"
                            + $" | Lhand-gun {Dist(lh):F2} Lwing-gun {meshDist:F2} | RH {(rh - pos).ToString("F2")} LH {(lh - pos).ToString("F2")} LArm {(Bone("LeftArm").position - pos).ToString("F2")} RArm {(Bone("RightArm").position - pos).ToString("F2")} ground {ground:F2}");

                        for (int view = 0; view < views.Length; view++)
                        {
                            var camGo = new GameObject("PoseCam") { hideFlags = HideFlags.HideAndDontSave };
                            made.Add(camGo);
                            var cam = camGo.AddComponent<Camera>();
                            cam.clearFlags = CameraClearFlags.SolidColor;
                            cam.backgroundColor = new Color(0.62f, 0.74f, 0.86f);
                            cam.fieldOfView = 26f;
                            var look = pos + new Vector3(0, 0.95f, 0.15f);
                            cam.transform.position = look + views[view].normalized * 5.4f;
                            cam.transform.LookAt(look, view == 3 ? Vector3.forward : Vector3.up);
                            var rt = RenderTexture.GetTemporary(S, S, 24);
                            cam.targetTexture = rt;
                            cam.Render();
                            var prev = RenderTexture.active;
                            RenderTexture.active = rt;
                            sheet.ReadPixels(new Rect(0, 0, S, S), col * S, (views.Length - 1 - view) * S);
                            RenderTexture.active = prev;
                            cam.targetTexture = null;
                            RenderTexture.ReleaseTemporary(rt);
                            Object.DestroyImmediate(camGo);
                        }
                        Object.DestroyImmediate(go);
                        Object.DestroyImmediate(gun);
                    }
                    sheet.Apply();
                    File.WriteAllBytes($"Temp/pose_{Names[gi]}.png", sheet.EncodeToPNG());
                    Object.DestroyImmediate(sheet);
                }
                Sweep(prefab, ctrl, log);
                WalkStrip(prefab, mat, ctrl);
                ThrowStrip(prefab, mat, ctrl, log);
                SwapStrip(prefab, mat, ctrl, log);
                log.AppendLine("done " + System.DateTime.Now.ToString("HH:mm:ss"));
            }
            catch (System.Exception e) { log.AppendLine(e.ToString()); Debug.LogException(e); }
            finally
            {
                foreach (var o in made) if (o != null) Object.DestroyImmediate(o);
                File.WriteAllText(Metrics, log.ToString());
            }
        }
    }
}
