using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Blockov.EditorTools
{
    /// <summary>
    /// 펭귄 캐릭터 애니메이션 (2026-12-13).
    ///  1) Resources/Characters/Penguin/Anims/*.fbx 가져오기 설정: Humanoid, 아바타는 **클립 자신의 뼈대로** 만든다(v19), 클립 이름 = 파일 이름(Penguin_ 뺌),
    ///     반복 여부, 루트 움직임은 모두 포즈에 굽기(제자리, 위치는 서버가 정함)
    ///     ※ 펭귄 아바타를 복사(CopyFromOther)하면 안 된다: 클립 대부분은 예전 펭귄(V1) 뼈대로 만든 것이라 뼈 길이·기본 회전이 지금 모델과 달라
    ///       몸이 꼬이고 기울어진다(Unity 로그 "Copied Avatar Rig Configuration mis-match"). 자기 뼈대로 만들면 Humanoid가 지금 모델로 옮겨 준다
    ///  2) 마스크 2개와 Animator 컨트롤러(PenguinAnimator.controller)를 코드로 만든다 (v19, 2026-12-23: 섞이는 상태를 없애고 단순하게)
    ///     - Base(온몸): Move(2D 방향 블렌드: 정지 + Walk 8방향, 속도 MoveSpeed; 정지 = AimBlend로 Rifle_Idle ↔ 조준 대기) / Jump(트리거) / Death(Dead).
    ///       걷기 클립은 온몸이 총을 겨눈 자세라 팔도 그대로 쓴다 (예전엔 팔만 Rifle_Idle로 덮어써 몸통과 40° 어긋났다)
    ///     - Upper(두 팔 덮어쓰기): 평소 무게 0, 무기 교체 때만 총을 내린 자세 Stow_<묶음>
    ///     - Recoil(상체 더하기): 평소 빈 상태, Fire(Firing_Rifle) · Hit(Hit_Reaction)의 "첫 프레임에서 달라진 만큼"만 지금 자세에 더한다
    ///       → 서 있든 걷든 자세가 바뀌지 않고 반동만 보인다. 코드가 쏘는 순간 Play로 처음부터 재생(전환 없음)해 총구 화염과 맞는다
    ///     - Base 슬라이딩(v17, 2026-12-17): Sliding이 켜지면 SlideDive(철퍼덕 엎드리기, 1회) → SlideLoop(배로 미끄러지기, 반복)
    ///       → 꺼지면 SlideGetUp(일어나기, 1회) → Move. 세 클립은 이 빌더가 근육값으로 만든다(Penguin_Slide_*.anim, 직접 고치지 말 것).
    ///       몸을 눕히는 것도 클립(Root 회전·높이)이 한다 — 각 키의 높이는 모델을 실제로 그 자세로 놓아 보고 배·발이 바닥에 닿게 맞춘다.
    ///       세 상태의 태그 = "Slide": 그동안 CharacterModel이 Upper·Recoil 레이어 무게를 0으로 내려 팔·머리까지 Base 클립이 맡는다
    ///     - 조준 대기 = Rifle_Aiming_Idle (Firing_Rifle과 같은 소총 팩), 없으면 Idle_Aiming
    ///     - 무기 자세(2026-12-23): Move = Direct 블렌드(무게 WRifle·WPistol·WLauncher·WMG) 안에 무기 묶음마다 같은 모양의 2D 이동 블렌드.
    ///       클립은 묶음마다 13개를 이 빌더가 굽는다(Weapons/Penguin_<묶음>_<동작>.anim, 직접 고치지 말 것 — WeaponPoses 표를 고친다):
    ///       몸은 정면으로 곧게, 두 날개는 총에 닿게 풀고, 걷기의 발 박자·방향은 Mixamo 걷기 팩(SourceDir)에서 가져온다. 까닭은 아래 '무기 자세' 주석
    ///       Recoil 레이어에 묶음마다 Fire 상태(Fire·Fire_Pistol·Fire_Launcher·Fire_MG). CharacterModel.SetWeaponPose가 무게를 0.15초에 걸쳐 옮긴다
    ///     - Throw(상체 덮어쓰기, 12-23 밤): 평소 빈 상태, ThrowReady·Throw = 투척 (BuildThrowClips)
    /// 자동으로 다시 만든다: 컨트롤러가 없거나, 이 스크립트·Penguin.fbx·Anims/*.fbx 중 하나라도 컨트롤러보다 새로우면
    /// (스크립트 컴파일 뒤, 해당 에셋을 가져온 뒤, 플레이를 끝낸 뒤). 직접: 메뉴 Blockov/Character/Build Penguin Animator.
    /// 런타임 쪽 파라미터 이름은 Blockov.Game.CharacterModel과 같아야 한다.
    /// </summary>
    [InitializeOnLoad]
    public static class PenguinAnimatorBuilder
    {
        const string Dir = "Assets/Resources/Characters/Penguin";
        const string ModelPath = Dir + "/Penguin.fbx";
        const string AnimDir = Dir + "/Anims";
        /// <summary>
        /// 걷기 원본 (2026-12-23: Mixamo Rifle 8-Way Locomotion Pack·Pistol/Handgun Locomotion Pack에서 쓰는 12개만, 이름 = Penguin_(Rifle|Pistol)_Walk_방향).
        /// 빌더가 발 자취만 읽는다 → 게임 빌드에 들어가지 않게 Resources 밖에 둔다
        /// </summary>
        const string SourceDir = "Assets/PenguinAnimSources";
        const string ControllerPath = Dir + "/PenguinAnimator.controller";
        const string MaskPath = Dir + "/PenguinUpperBody.mask";
        const string RecoilMaskPath = Dir + "/PenguinRecoil.mask";
        const string SelfPath = "Assets/Editor/PenguinAnimatorBuilder.cs";
        /// <summary>더하기(Additive) 레이어에 쓰는 클립: 첫 프레임을 기준 자세로 삼는다</summary>
        static readonly HashSet<string> Additives = new HashSet<string> { "Firing_Rifle", "Hit_Reaction" };
        static bool s_building, s_scheduled;

        static readonly HashSet<string> Loops = new HashSet<string>
            { "Rifle_Idle", "Idle_Aiming", "Rifle_Aiming_Idle", "Walk_Forward", "Walk_Backward", "Walk_Left", "Walk_Right" };

        static PenguinAnimatorBuilder()
        {
            Schedule();
            EditorApplication.playModeStateChanged += s => { if (s == PlayModeStateChange.EnteredEditMode) Schedule(); };
        }

        /// <summary>다음 에디터 틱에 필요하면 다시 만든다 (플레이 중이면 플레이가 끝난 뒤)</summary>
        public static void Schedule()
        {
            if (s_scheduled) return;
            s_scheduled = true;
            EditorApplication.delayCall += () =>
            {
                s_scheduled = false;
                if (s_building || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
                if (NeedsBuild()) Debug.Log(Build());
            };
        }

        static bool NeedsBuild()
        {
            if (!File.Exists(ModelPath)) return false;
            if (!File.Exists(ControllerPath)) return true;
            var built = File.GetLastWriteTimeUtc(ControllerPath);
            if (File.Exists(SelfPath) && File.GetLastWriteTimeUtc(SelfPath) > built) return true;
            if (File.GetLastWriteTimeUtc(ModelPath) > built) return true;
            foreach (var d in new[] { AnimDir, SourceDir }.Where(Directory.Exists))
                foreach (var f in Directory.GetFiles(d, "*.fbx"))
                    if (File.GetLastWriteTimeUtc(f) > built) return true;
            return false;
        }

        /// <summary>펭귄 모델·애니메이션을 가져오면 다시 만들지 확인</summary>
        sealed class Watcher : AssetPostprocessor
        {
            static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                if (s_building) return;
                foreach (var p in imported.Concat(deleted).Concat(moved))
                    if ((p.StartsWith(Dir + "/") || p.StartsWith(SourceDir + "/")) && p.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase)) { Schedule(); return; }
            }
        }

        [MenuItem("Blockov/Character/Build Penguin Animator", priority = 60)]
        static void Menu() => Debug.Log(Build());

        public static string Build()
        {
            s_building = true;
            try { return BuildInner(); }
            finally { s_building = false; }
        }

        static string BuildInner()
        {
            var avatar = AssetDatabase.LoadAllAssetsAtPath(ModelPath).OfType<Avatar>().FirstOrDefault();
            if (avatar == null || !avatar.isHuman || !avatar.isValid)
                return "[PenguinAnimator] [오류] Penguin.fbx 아바타가 유효한 Humanoid가 아님 → 모델 Rig 설정(Humanoid) 확인";

            // 1) 클립 가져오기 설정
            var clips = new Dictionary<string, AnimationClip>();
            var badRig = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { AnimDir, SourceDir }.Where(AssetDatabase.IsValidFolder).ToArray()))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (!(AssetImporter.GetAtPath(p) is ModelImporter mi)) continue;
                string name = Path.GetFileNameWithoutExtension(p).Replace("Penguin_", "");
                // 모델(아바타)을 바꿨을 수 있으니 메뉴로 만들 때는 항상 다시 가져온다 (클립 13개, 금방)
                if (Configure(mi, name)) mi.SaveAndReimport();
                else AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate);
                var clip = AssetDatabase.LoadAllAssetsAtPath(p).OfType<AnimationClip>()
                    .FirstOrDefault(c => !c.name.StartsWith("__preview__"));
                if (clip != null) clips[name] = clip;
                var own = AssetDatabase.LoadAllAssetsAtPath(p).OfType<Avatar>().FirstOrDefault();
                if (clip == null || !clip.isHumanMotion || own == null || !own.isValid || !own.isHuman) badRig.Add(name);
            }
            AnimationClip C(string n) => clips.TryGetValue(n, out var c) ? c : null;

            // 2) 마스크: Upper = 팔·손·머리, Recoil = 거기에 척추까지 (다리·골반은 항상 Base)
            AvatarMask Mask(string path, params AvatarMaskBodyPart[] parts)
            {
                var m = AssetDatabase.LoadAssetAtPath<AvatarMask>(path);
                if (m == null) { m = new AvatarMask(); AssetDatabase.CreateAsset(m, path); }
                for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
                    m.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, parts.Contains((AvatarMaskBodyPart)i));
                EditorUtility.SetDirty(m);
                return m;
            }
            var mask = Mask(MaskPath, AvatarMaskBodyPart.LeftArm, AvatarMaskBodyPart.RightArm,
                AvatarMaskBodyPart.LeftFingers, AvatarMaskBodyPart.RightFingers);
            var recoilMask = Mask(RecoilMaskPath, AvatarMaskBodyPart.Body, AvatarMaskBodyPart.Head, AvatarMaskBodyPart.LeftArm, AvatarMaskBodyPart.RightArm,
                AvatarMaskBodyPart.LeftFingers, AvatarMaskBodyPart.RightFingers);

            // 2-1) 슬라이딩 클립 3개 (기준 자세 = Rifle_Idle 첫 프레임)
            var slide = BuildSlideClips(C("Rifle_Idle"), avatar);

            // 3) 컨트롤러 (다시 만들 때 예전 것은 휴지통으로)
            if (File.Exists(ControllerPath)) AssetDatabase.MoveAssetToTrash(ControllerPath);
            var ctrl = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
            ctrl.AddParameter("MoveX", AnimatorControllerParameterType.Float);
            ctrl.AddParameter("MoveZ", AnimatorControllerParameterType.Float);
            ctrl.AddParameter(new AnimatorControllerParameter { name = "MoveSpeed", type = AnimatorControllerParameterType.Float, defaultFloat = 1f });
            ctrl.AddParameter("AimBlend", AnimatorControllerParameterType.Float);
            ctrl.AddParameter(new AnimatorControllerParameter { name = "FireSpeed", type = AnimatorControllerParameterType.Float, defaultFloat = 1f });
            ctrl.AddParameter("Dead", AnimatorControllerParameterType.Bool);
            ctrl.AddParameter("Jump", AnimatorControllerParameterType.Trigger);
            ctrl.AddParameter("Sliding", AnimatorControllerParameterType.Bool);
            // 엎드리기·일어나기 재생 속도: 슬라이딩 1, 구르기는 단계 시간에 맞춤 (CharacterModel.SetSlideTiming)
            ctrl.AddParameter(new AnimatorControllerParameter { name = "DiveSpeed", type = AnimatorControllerParameterType.Float, defaultFloat = 1f });
            ctrl.AddParameter(new AnimatorControllerParameter { name = "GetUpSpeed", type = AnimatorControllerParameterType.Float, defaultFloat = 1f });

            // 무기 자세 무게 (Direct 블렌드, 합 = 1. 기본 소총)
            foreach (var g in WeaponPoses)
                ctrl.AddParameter(new AnimatorControllerParameter { name = g.Param, type = AnimatorControllerParameterType.Float, defaultFloat = g.Name == "Rifle" ? 1f : 0f });

            // 무기 묶음별 클립 (순서 = ClipKinds). 걷기 원본: 권총은 권총 팩, 나머지와 권총 대각선은 소총 팩(없으면 예전 Walk_*)
            AnimationClip WalkSource(string gName, string dir) =>
                (gName == "Pistol" ? C("Pistol_Walk_" + dir) : null) ?? C("Rifle_Walk_" + dir) ?? C("Walk_" + dir);
            var poseClips = new Dictionary<string, AnimationClip[]>();
            foreach (var g in WeaponPoses)
                poseClips[g.Name] = BuildWeaponClips(g, C("Rifle_Idle"), dir => WalkSource(g.Name, dir), avatar);

            // Base: 이동·점프·사망
            var sm = ctrl.layers[0].stateMachine;
            var move = ctrl.CreateBlendTreeInController("Move", out var tree, 0);
            tree.blendType = BlendTreeType.Direct;
            BlendTree MoveTree(string gName, AnimationClip[] k)
            {
                var t2 = new BlendTree
                {
                    name = "Move_" + gName, blendType = BlendTreeType.SimpleDirectional2D, blendParameter = "MoveX", blendParameterY = "MoveZ",
                    useAutomaticThresholds = false, hideFlags = HideFlags.HideInHierarchy,
                };
                AssetDatabase.AddObjectToAsset(t2, ctrl);
                // 정지 = 1D 블렌드 (AimBlend 0 들기 → 1 조준 대기)
                var idle = new BlendTree
                {
                    name = "Idle_" + gName, blendType = BlendTreeType.Simple1D, blendParameter = "AimBlend",
                    useAutomaticThresholds = false, hideFlags = HideFlags.HideInHierarchy,
                };
                AssetDatabase.AddObjectToAsset(idle, ctrl);
                if (k[0] != null) idle.AddChild(k[0], 0f);
                if (k[1] != null) idle.AddChild(k[1], 1f);
                t2.AddChild(idle, Vector2.zero);
                for (int i = 0; i < k.Length; i++)
                    if (k[i] != null && ClipKinds[i].StartsWith("Walk_")) t2.AddChild(k[i], WalkDir(ClipKinds[i]));
                return t2;
            }
            foreach (var g in WeaponPoses) tree.AddChild(MoveTree(g.Name, poseClips[g.Name]));
            var directChildren = tree.children;
            for (int i = 0; i < directChildren.Length; i++) directChildren[i].directBlendParameter = WeaponPoses[i].Param;
            tree.children = directChildren;
            move.speedParameterActive = true;
            move.speedParameter = "MoveSpeed";
            sm.defaultState = move;

            var jump = sm.AddState("Jump", new Vector3(300, 120));
            // 점프도 무기 묶음별 Direct 블렌드 (Mixamo Jump_Up은 몸이 57° 틀어지고 총을 놓아서 쓰지 않는다)
            var jumpTree = new BlendTree { name = "JumpTree", blendType = BlendTreeType.Direct, useAutomaticThresholds = false, hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(jumpTree, ctrl);
            foreach (var g in WeaponPoses) jumpTree.AddChild(poseClips[g.Name][7]);
            var jumpChildren = jumpTree.children;
            for (int i = 0; i < jumpChildren.Length; i++) jumpChildren[i].directBlendParameter = WeaponPoses[i].Param;
            jumpTree.children = jumpChildren;
            jump.motion = jumpTree;
            jump.tag = "Jump";
            var bDeath = sm.AddState("Death", new Vector3(300, 220));
            bDeath.motion = C("Death");

            Go(move, jump, 0.05f).AddCondition(AnimatorConditionMode.If, 0, "Jump");
            Exit(jump, move, 0.9f, 0.15f);
            Any(sm, bDeath, 0.1f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
            Go(bDeath, move, 0.2f).AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");

            // 슬라이딩: 엎드리기 → 루프 → 일어나기 (사망은 Any State가 먼저)
            if (slide != null)
            {
                var sDive = sm.AddState("SlideDive", new Vector3(550, 0)); sDive.motion = slide[0]; sDive.tag = "Slide"; sDive.speedParameterActive = true; sDive.speedParameter = "DiveSpeed";
                var sLoop = sm.AddState("SlideLoop", new Vector3(800, 0)); sLoop.motion = slide[1]; sLoop.tag = "Slide";
                var sUp = sm.AddState("SlideGetUp", new Vector3(675, 120)); sUp.motion = slide[2]; sUp.tag = "Slide"; sUp.speedParameterActive = true; sUp.speedParameter = "GetUpSpeed";
                Go(move, sDive, 0.05f).AddCondition(AnimatorConditionMode.If, 0, "Sliding");
                Go(jump, sDive, 0.08f).AddCondition(AnimatorConditionMode.If, 0, "Sliding");
                // 엎드리는 도중 손을 떼도 배가 바닥에 닿은 뒤(75%)에 일어난다
                var diveUp = Exit(sDive, sUp, 0.75f, 0.08f); diveUp.AddCondition(AnimatorConditionMode.IfNot, 0, "Sliding");
                Exit(sDive, sLoop, 0.97f, 0.03f);
                Go(sLoop, sUp, 0.06f).AddCondition(AnimatorConditionMode.IfNot, 0, "Sliding");
                Go(sUp, sDive, 0.08f).AddCondition(AnimatorConditionMode.If, 0, "Sliding");
                Exit(sUp, move, 0.92f, 0.08f);
            }

            // Upper · Recoil: 평소에는 빈 상태(아무것도 덮어쓰지 않음). 코드(CharacterModel)가 상태를 직접 재생하고, 끝나면 빈 상태로 돌아온다
            AnimatorStateMachine Layer(string n, AvatarMask m, AnimatorLayerBlendingMode mode)
            {
                var l = new AnimatorStateMachine { name = n, hideFlags = HideFlags.HideInHierarchy };
                AssetDatabase.AddObjectToAsset(l, ctrl);
                ctrl.AddLayer(new AnimatorControllerLayer { name = n, stateMachine = l, avatarMask = m, blendingMode = mode, defaultWeight = 1f });
                l.defaultState = l.AddState("Empty", new Vector3(0, 0));
                return l;
            }
            var up = Layer("Upper", mask, AnimatorLayerBlendingMode.Override);
            // 무기 교체: 묶음마다 총을 내린 자세 하나. 레이어 무게는 CharacterModel.UpdateSwap이 0 → 1 → 0으로 움직인다
            for (int gi = 0; gi < WeaponPoses.Length; gi++)
                up.AddState("Stow_" + WeaponPoses[gi].Name, new Vector3(250, 70 * gi)).motion = poseClips[WeaponPoses[gi].Name][System.Array.IndexOf(ClipKinds, "Stow")];

            var rc = Layer("Recoil", recoilMask, AnimatorLayerBlendingMode.Additive);
            for (int gi = 0; gi < WeaponPoses.Length; gi++)
            {
                var g = WeaponPoses[gi];
                var fire = rc.AddState(g.FireState, new Vector3(250, -60 - 70 * gi));
                fire.motion = poseClips[g.Name][6];
                fire.speedParameterActive = true;       // 쿨타임이 클립(0.27초)보다 짧은 무기는 빨리 재생
                fire.speedParameter = "FireSpeed";
                Exit(fire, rc.defaultState, 0.95f, 0.05f);
            }
            // Throw: 투척 (상체 덮어쓰기). 코드가 ThrowReady(누르는 동안) · Throw(뗄 때)를 재생
            var thr = BuildThrowClips(C("Grenade_Throw"), C("Rifle_Idle"), avatar);
            var tl = Layer("Throw", recoilMask, AnimatorLayerBlendingMode.Override);
            var tReady = tl.AddState("ThrowReady", new Vector3(250, -60)); tReady.motion = thr?[0];     // 끝 프레임에서 기다린다
            var tThrow = tl.AddState("Throw", new Vector3(250, 60)); tThrow.motion = thr?[1];
            Exit(tThrow, tl.defaultState, 0.75f, 0.12f);

            var hit = rc.AddState("Hit", new Vector3(250, 60));
            hit.motion = C("Hit_Reaction");
            Exit(hit, rc.defaultState, 0.9f, 0.05f);

            EditorUtility.SetDirty(ctrl);
            AssetDatabase.SaveAssets();
            var missing = ClipKinds.Where(k => k.StartsWith("Walk_")).Select(k => "Rifle_" + k)
                .Concat(new[] { "Pistol_Walk_Forward", "Pistol_Walk_Backward", "Pistol_Walk_Left", "Pistol_Walk_Right", "Rifle_Idle", "Death", "Hit_Reaction", "Grenade_Throw" }).Where(n => C(n) == null).ToArray();
            return $"[PenguinAnimator] 컨트롤러 생성: 클립 {clips.Count}개" + (slide != null ? " + 슬라이딩 3개" : " / 슬라이딩 클립 못 만듦(Rifle_Idle 없음)")
                   + $" + 무기 자세 {WeaponPoses.Length}묶음" 
                   + (missing.Length > 0 ? " / 없음: " + string.Join(", ", missing) : "")
                   + (badRig.Count > 0 ? " / [오류] Humanoid 아바타를 만들지 못한 클립: " + string.Join(", ", badRig) : "");
        }

        // ───────── 슬라이딩 클립 (v17, 2026-12-17) ─────────
        // 근육 방향 (이 펭귄 리그에서 찍어 보고 확인): Spine/Chest/Neck/Head + = 뒤로 젖힘·고개 듦,
        // Arm Front-Back + = 팔을 뒤로, Arm Down-Up − = 팔을 몸통 쪽(엎드리면 발 쪽)으로, Upper Leg Front-Back − = 다리를 앞으로,
        // Lower Leg Stretch 1 = 무릎 폄, Foot Up-Down −1 = 발끝 뻗음. Root 회전 +X = 앞으로 엎드림
        const string SlideDivePath = Dir + "/Penguin_Slide_Dive.anim";
        const string SlideLoopPath = Dir + "/Penguin_Slide_Loop.anim";
        const string SlideGetUpPath = Dir + "/Penguin_Slide_GetUp.anim";
        /// <summary>화면 키 (m) = CharacterModel.TargetHeight. 키의 lift(m)를 모델 단위로 바꿀 때 쓴다</summary>
        const float GameHeight = 1.9f;

        static Dictionary<string, float> P(Dictionary<string, float> from, params object[] kv)
        {
            var d = from != null ? new Dictionary<string, float>(from) : new Dictionary<string, float>();
            for (int i = 0; i < kv.Length; i += 2)
            {
                string k = (string)kv[i];
                float v = System.Convert.ToSingle(kv[i + 1]);
                if (k.StartsWith("*")) { d["Left" + k.Substring(1)] = v; d["Right" + k.Substring(1)] = v; }   // "* Arm Down-Up" = 양쪽
                else d[k] = v;
            }
            return d;
        }

        /// <summary>키 하나: 시각, 근육 자세, 몸 기울기(앞 +, 도), 옆 흔들림(도), 바닥에서 띄울 높이(m, 화면 기준; − = 눌림)</summary>
        struct SlideKey
        {
            public float T, Tilt, Roll, Lift;
            public Dictionary<string, float> Pose;
            public SlideKey(float t, Dictionary<string, float> pose, float tilt, float lift = 0f, float roll = 0f)
            { T = t; Pose = pose; Tilt = tilt; Lift = lift; Roll = roll; }
        }

        /// <summary>[0] 엎드리기, [1] 루프, [2] 일어나기. 기준 클립이 없으면 null</summary>
        static AnimationClip[] BuildSlideClips(AnimationClip baseClip, Avatar avatar)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if (baseClip == null || prefab == null) return null;

            // 서 있는 자세 = Rifle_Idle 첫 프레임 (Move의 정지 자세와 같아 일어나기 끝이 자연스럽게 이어진다). IK 목표·Root는 뺀다
            var stand = new Dictionary<string, float>();
            foreach (var b in AnimationUtility.GetCurveBindings(baseClip))
            {
                string n = b.propertyName;
                if (n.StartsWith("Root") || n.EndsWith("T.x") || n.EndsWith("T.y") || n.EndsWith("T.z")
                    || n.EndsWith("Q.x") || n.EndsWith("Q.y") || n.EndsWith("Q.z") || n.EndsWith("Q.w")) continue;
                stand[n] = AnimationUtility.GetEditorCurve(baseClip, b).Evaluate(0f);
            }
            stand = P(stand, "Neck Turn Left-Right", 0, "Head Turn Left-Right", 0);

            // 엎드려 미끄러지는 기본 자세 (사진: 배를 대고 고개를 들고, 날개는 옆·뒤로 조금 펼치고, 다리는 뒤로 쭉)
            var lie = P(stand, "Spine Front-Back", 0.35, "Chest Front-Back", 0.35, "UpperChest Front-Back", 0.3,
                "Spine Left-Right", 0, "Chest Left-Right", 0, "UpperChest Left-Right", 0,
                "Spine Twist Left-Right", 0, "Chest Twist Left-Right", 0, "UpperChest Twist Left-Right", 0,
                "Neck Nod Down-Up", 0.6, "Head Nod Down-Up", 0.6, "Neck Tilt Left-Right", 0, "Head Tilt Left-Right", 0,
                "* Shoulder Down-Up", 0, "* Shoulder Front-Back", 0,
                "* Arm Front-Back", 0.5, "* Arm Down-Up", -0.3, "* Arm Twist In-Out", 0,
                "* Forearm Stretch", 1, "* Forearm Twist In-Out", 0, "* Hand Down-Up", 0, "* Hand In-Out", 0,
                "* Upper Leg Front-Back", 0.4, "* Upper Leg In-Out", 0.1, "* Upper Leg Twist In-Out", 0,
                "* Lower Leg Stretch", 1, "* Lower Leg Twist In-Out", 0, "* Foot Up-Down", -1, "* Foot Twist In-Out", 0);
            // 웅크려 도약 준비 (무릎 굽히고 날개를 뒤로 젖힘)
            var crouch = P(stand, "Spine Front-Back", -0.25, "Chest Front-Back", -0.15, "Neck Nod Down-Up", 0.3, "Head Nod Down-Up", 0.2,
                "* Shoulder Down-Up", 0, "* Shoulder Front-Back", 0,
                "* Arm Front-Back", 0.9, "* Arm Down-Up", 0.1, "* Forearm Stretch", 1, "* Forearm Twist In-Out", 0,
                "* Upper Leg Front-Back", 0.1, "* Lower Leg Stretch", 0.2, "* Foot Up-Down", 0.3);
            // 공중: 몸을 젖히고 날개를 펼침
            var flight = P(lie, "Spine Front-Back", 0.5, "Chest Front-Back", 0.45, "Neck Nod Down-Up", 0.7, "Head Nod Down-Up", 0.8,
                "* Arm Front-Back", 0.6, "* Arm Down-Up", 0.15, "* Upper Leg Front-Back", 0.6);
            // 배가 바닥에 철퍼덕 (몸이 눌리고 고개·날개가 처짐)
            var impact = P(lie, "Spine Front-Back", 0.15, "Chest Front-Back", 0.15, "Neck Nod Down-Up", 0.3, "Head Nod Down-Up", 0.3,
                "* Arm Down-Up", -0.05, "* Arm Front-Back", 0.4);
            // 루프: 날개를 번갈아 살짝 파닥이고 고개가 까딱
            var loopA = P(lie, "Left Arm Down-Up", -0.2, "Right Arm Down-Up", -0.4, "Head Nod Down-Up", 0.65);
            var loopB = P(lie, "Left Arm Down-Up", -0.4, "Right Arm Down-Up", -0.2, "Head Nod Down-Up", 0.55);
            // 일어나기: 날개로 바닥을 짚고 무릎을 당김
            var push = P(lie, "Spine Front-Back", 0.5, "Neck Nod Down-Up", 0.7, "Head Nod Down-Up", 0.8,
                "* Arm Front-Back", -0.5, "* Arm Down-Up", -0.6, "* Upper Leg Front-Back", 0.0, "* Lower Leg Stretch", 0.3, "* Foot Up-Down", 0);

            var dive = new[]        // 0.32초
            {
                new SlideKey(0.00f, stand, 0f),
                new SlideKey(0.07f, crouch, 8f),
                new SlideKey(0.17f, flight, 55f, 0.22f),
                new SlideKey(0.24f, impact, 86f, -0.03f),
                new SlideKey(0.32f, lie, 80f),
            };
            var loop = new[]        // 1초 반복 (처음 = 끝)
            {
                new SlideKey(0.00f, lie, 80f),
                new SlideKey(0.25f, loopA, 80f, 0f, 2.5f),
                new SlideKey(0.50f, lie, 80f),
                new SlideKey(0.75f, loopB, 80f, 0f, -2.5f),
                new SlideKey(1.00f, lie, 80f),
            };
            var getUp = new[]       // 0.36초
            {
                new SlideKey(0.00f, lie, 80f),
                new SlideKey(0.10f, push, 68f),
                new SlideKey(0.22f, crouch, 10f, 0.12f),
                new SlideKey(0.30f, stand, -4f),
                new SlideKey(0.36f, stand, 0f),
            };

            var go = (GameObject)Object.Instantiate(prefab);
            go.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                var anim = go.GetComponentInChildren<Animator>();
                var smr = go.GetComponentInChildren<SkinnedMeshRenderer>();
                if (anim == null || smr == null) return null;
                anim.avatar = avatar;
                float hs = anim.humanScale > 1e-4f ? anim.humanScale : 1f;
                // 모델 단위 키 (서 있는 자세의 높이로 잰다) → 화면 1.9m
                float modelHeight = Ground(go, smr, stand, 0f, 0f, 1f, out _);
                float perMeter = modelHeight / GameHeight;
                return new[]
                {
                    MakeSlideClip(SlideDivePath, "Penguin_Slide_Dive", dive, false, go, smr, hs, perMeter),
                    MakeSlideClip(SlideLoopPath, "Penguin_Slide_Loop", loop, true, go, smr, hs, perMeter),
                    MakeSlideClip(SlideGetUpPath, "Penguin_Slide_GetUp", getUp, false, go, smr, hs, perMeter),
                };
            }
            finally { Object.DestroyImmediate(go); }
        }

        /// <summary>
        /// 모델을 이 자세(RootT.y = ry)로 놓고 가장 낮은 점(모델 단위, 루트 = 원점)을 잰다. 반환값 = 키(최고 − 최저)
        /// </summary>
        static float Ground(GameObject go, SkinnedMeshRenderer smr, Dictionary<string, float> pose, float tilt, float roll, float ry, out float minY)
        {
            var clip = new AnimationClip();
            var q = Quaternion.AngleAxis(tilt, Vector3.right) * Quaternion.AngleAxis(roll, Vector3.forward);
            foreach (var kv in pose) Set(clip, kv.Key, AnimationCurve.Constant(0, 1, kv.Value));
            Set(clip, "RootT.x", AnimationCurve.Constant(0, 1, 0)); Set(clip, "RootT.y", AnimationCurve.Constant(0, 1, ry)); Set(clip, "RootT.z", AnimationCurve.Constant(0, 1, 0));
            Set(clip, "RootQ.x", AnimationCurve.Constant(0, 1, q.x)); Set(clip, "RootQ.y", AnimationCurve.Constant(0, 1, q.y));
            Set(clip, "RootQ.z", AnimationCurve.Constant(0, 1, q.z)); Set(clip, "RootQ.w", AnimationCurve.Constant(0, 1, q.w));
            go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            go.transform.localScale = Vector3.one;
            BakeRoot(clip, false);
            clip.SampleAnimation(go, 0f);
            go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var baked = new UnityEngine.Mesh();
            smr.BakeMesh(baked, true);
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var v in baked.vertices)
            {
                float y = smr.transform.TransformPoint(v).y;
                if (y < lo) lo = y;
                if (y > hi) hi = y;
            }
            Object.DestroyImmediate(baked);
            Object.DestroyImmediate(clip);
            minY = lo;
            return hi - lo;
        }

        static void Set(AnimationClip clip, string prop, AnimationCurve c) =>
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), prop), c);

        static AnimationClip MakeSlideClip(string path, string name, SlideKey[] keys, bool loop,
            GameObject go, SkinnedMeshRenderer smr, float humanScale, float perMeter)
        {
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (clip == null) { clip = new AnimationClip(); AssetDatabase.CreateAsset(clip, path); }
            clip.ClearCurves();
            clip.name = name;

            // 키마다 높이: RootT.y = 1에 놓아 본 최저점이 바닥(0)에 오도록 + lift
            var rootY = new float[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                Ground(go, smr, keys[i].Pose, keys[i].Tilt, keys[i].Roll, 1f, out float lo);
                rootY[i] = 1f + (-lo + keys[i].Lift * perMeter) / humanScale;
            }

            AnimationCurve Curve(System.Func<int, float> value)
            {
                var c = new AnimationCurve();
                for (int i = 0; i < keys.Length; i++) c.AddKey(keys[i].T, value(i));
                for (int i = 0; i < c.length; i++)
                {
                    AnimationUtility.SetKeyLeftTangentMode(c, i, AnimationUtility.TangentMode.ClampedAuto);
                    AnimationUtility.SetKeyRightTangentMode(c, i, AnimationUtility.TangentMode.ClampedAuto);
                }
                return c;
            }
            foreach (var muscle in keys[0].Pose.Keys)
                Set(clip, muscle, Curve(i => keys[i].Pose.TryGetValue(muscle, out var v) ? v : 0f));
            Set(clip, "RootT.x", Curve(i => 0f));
            Set(clip, "RootT.y", Curve(i => rootY[i]));
            Set(clip, "RootT.z", Curve(i => 0f));
            Quaternion Q(int i) => Quaternion.AngleAxis(keys[i].Tilt, Vector3.right) * Quaternion.AngleAxis(keys[i].Roll, Vector3.forward);
            Set(clip, "RootQ.x", Curve(i => Q(i).x));
            Set(clip, "RootQ.y", Curve(i => Q(i).y));
            Set(clip, "RootQ.z", Curve(i => Q(i).z));
            Set(clip, "RootQ.w", Curve(i => Q(i).w));

            BakeRoot(clip, loop);
            EditorUtility.SetDirty(clip);
            return clip;
        }

        /// <summary>
        /// 루트 방향·높이·수평 위치를 모두 포즈에 굽는다. applyRootMotion이 꺼져 있어 굽지 않은 높이 변화는 버려진다
        /// (v19 전에는 굽지 않아서 엎드릴 때 선 높이에 떠 있고, 일어날 때는 엎드린 높이에 파묻혔다)
        /// </summary>
        static void BakeRoot(AnimationClip clip, bool loop)
        {
            var st = AnimationUtility.GetAnimationClipSettings(clip);
            st.loopTime = loop;
            st.loopBlend = false;
            st.loopBlendOrientation = true; st.keepOriginalOrientation = true;
            st.loopBlendPositionY = true; st.keepOriginalPositionY = true; st.heightFromFeet = false;
            st.loopBlendPositionXZ = true; st.keepOriginalPositionXZ = true;
            AnimationUtility.SetAnimationClipSettings(clip, st);
        }

        // ───────── 무기 자세 (2026-12-23) ─────────
        // 사람용 소총 클립은 몸을 42° 틀고 숙여 겨누는 자세라, 몸통이 둥글고 날개가 짧은 펭귄에게 그대로 옮기면
        // 몸은 옆을 보고 왼쪽 날개는 총에서 0.5m 떨어진다. 그래서 클립을 그대로 쓰지 않고 이 빌더가 새로 굽는다:
        //  - 몸: Rifle_Idle의 곧게 선 자세 + 조금 틀기(Blade) + 조금 숙이기(Lean). 머리는 정면을 보게 푼다
        //  - 팔: 총 자리(오른손 GunAt, 방향 = 정면 또는 LowPitch만큼 아래)를 먼저 정하고 두 날개가 총에 닿는 근육값을 푼다(Solve)
        //  - 걷기: Mixamo 걷기(SourceDir)에서 발의 움직임(박자·방향·들기)만 가져와 다리 근육값을 풀고, 매 프레임 발바닥을 바닥에 맞춘다
        //  - 반동: 총이 뒤로 Kick만큼 밀린 자세를 풀어 왕복 (두 날개가 총을 놓지 않는다)
        // 길이는 모두 화면 기준 m, 좌표는 발 가운데 원점, +z 앞, +x 오른쪽. 확인: 메뉴 Blockov/Character/Check Weapon Poses
        const string WeaponClipDir = Dir + "/Weapons";

        sealed class WeaponPose
        {
            public string Name, Param, FireState;
            /// <summary>대표 무기 번호 (총 크기 = CharacterView.GunSize)</summary>
            public byte Weapon;
            public int Pose;
            /// <summary>오른손 자리: 조준, 평소(총구를 LowPitch만큼 내림)</summary>
            public Vector3 AimAt, LowAt;
            /// <summary>왼손이 잡는 곳: 오른손에서 총열을 따라 앞으로 (m)</summary>
            public float Fore;
            /// <summary>조준할 때 몸을 오른쪽으로 트는 각도, 걸을 때 앞으로 숙이는 각도</summary>
            public float Blade, Lean = 5f;
            /// <summary>반동으로 총이 뒤로 밀리는 거리 (m)</summary>
            public float Kick;
        }

        /// <summary>순서 = Direct 블렌드 자식 순서 = CharacterModel.Pose* 번호</summary>
        static readonly WeaponPose[] WeaponPoses =
        {
            // 소총·저격총·샷건: 가슴 앞에 받쳐 듦
            new WeaponPose { Name = "Rifle", Param = "WRifle", FireState = "Fire", Weapon = 5, Pose = 0,
                AimAt = new Vector3(0.05f, 1.02f, 0.42f), LowAt = new Vector3(0.05f, 0.90f, 0.42f), Fore = 0.16f, Blade = 10f, Kick = 0.05f },
            // 권총: 몸 가운데 앞에서 두 날개로 모아 쥠
            new WeaponPose { Name = "Pistol", Param = "WPistol", FireState = "Fire_Pistol", Weapon = 1, Pose = 1,
                AimAt = new Vector3(0.03f, 1.12f, 0.42f), LowAt = new Vector3(0.03f, 0.90f, 0.42f), Fore = 0.06f, Blade = 0f, Kick = 0.04f },
            // 유탄발사기: 소총보다 높게
            new WeaponPose { Name = "Launcher", Param = "WLauncher", FireState = "Fire_Launcher", Weapon = 6, Pose = 2,
                AimAt = new Vector3(0.05f, 1.10f, 0.42f), LowAt = new Vector3(0.05f, 0.92f, 0.42f), Fore = 0.14f, Blade = 10f, Kick = 0.10f },
            // 기관총: 허리춤에 낮게
            new WeaponPose { Name = "MG", Param = "WMG", FireState = "Fire_MG", Weapon = 4, Pose = 3,
                AimAt = new Vector3(0.05f, 0.86f, 0.44f), LowAt = new Vector3(0.05f, 0.82f, 0.44f), Fore = 0.14f, Blade = 10f, Kick = 0.025f },
        };

        /// <summary>근육값으로 자세를 놓고 뼈 자리를 읽는 작업대 (모델 배율 1, 자리는 화면 기준 m로 돌려준다)</summary>
        sealed class Rig : System.IDisposable
        {
            public readonly GameObject Go;
            readonly HumanPoseHandler _h;
            readonly SkinnedMeshRenderer _smr;
            readonly Dictionary<string, Transform> _bones = new Dictionary<string, Transform>();
            public readonly Transform LTip, RTip;
            readonly Quaternion _headBind, _chestBind;
            public readonly float HumanScale;
            HumanPose _p;

            public Rig(GameObject prefab, Avatar avatar)
            {
                Go = (GameObject)Object.Instantiate(prefab);
                Go.hideFlags = HideFlags.HideAndDontSave;
                Go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                Go.transform.localScale = Vector3.one;
                _smr = Go.GetComponentInChildren<SkinnedMeshRenderer>();
                foreach (var t in Go.GetComponentsInChildren<Transform>()) _bones[t.name.Substring(t.name.IndexOf(':') + 1)] = t;
                _headBind = _bones["Head"].rotation; _chestBind = _bones["Spine2"].rotation;
                HumanScale = Go.GetComponentInChildren<Animator>().humanScale;
                LTip = Far(_bones["LeftHand"]); RTip = Far(_bones["RightHand"]);
                _h = new HumanPoseHandler(avatar, Go.transform);
                _h.GetHumanPose(ref _p);
            }
            static Transform Far(Transform hand) => hand.GetComponentsInChildren<Transform>().OrderByDescending(t => (t.position - hand.position).sqrMagnitude).First();
            public void Apply(float[] m, Vector3 t, Quaternion q)
            {
                _p.muscles = m; _p.bodyPosition = t; _p.bodyRotation = q;
                _h.SetHumanPose(ref _p);
            }
            public Transform Hips => _bones["Hips"];
            public Vector3 At(string bone) => At(_bones[bone]);
            public Vector3 At(Transform t) => t.position * GameHeight;
            /// <summary>가슴이 기본 자세에서 돌아간 만큼</summary>
            public Quaternion Chest => _bones["Spine2"].rotation * Quaternion.Inverse(_chestBind);
            public Vector3 HeadForward => _bones["Head"].rotation * Quaternion.Inverse(_headBind) * Vector3.forward;
            /// <summary>가장 낮은 정점 (모델 단위)</summary>
            public float MinY()
            {
                var m = new UnityEngine.Mesh();
                _smr.BakeMesh(m, true);
                float lo = float.MaxValue;
                foreach (var v in m.vertices) lo = Mathf.Min(lo, _smr.transform.TransformPoint(v).y);
                Object.DestroyImmediate(m);
                return lo;
            }
            public void Dispose() { _h.Dispose(); Object.DestroyImmediate(Go); }
        }

        static int M(string muscle)
        {
            int i = System.Array.IndexOf(HumanTrait.MuscleName, muscle);
            if (i < 0) throw new System.ArgumentException("근육 이름 없음: " + muscle);
            return i;
        }

        /// <summary>HumanTrait 이름 → 클립 곡선 이름 (손가락만 다르다: "Left Index 1 Stretched" → "LeftHand.Index.1 Stretched")</summary>
        static string CurveName(string muscle)
        {
            var r = System.Text.RegularExpressions.Regex.Match(muscle, "^(Left|Right) (Thumb|Index|Middle|Ring|Little) (.+)$");
            return r.Success ? $"{r.Groups[1].Value}Hand.{r.Groups[2].Value}.{r.Groups[3].Value}" : muscle;
        }

        /// <summary>residual이 0에 가까워지도록 m의 vars 칸을 고친다 (감쇠 최소제곱, 처음 값에서 멀어지면 reg만큼 벌점, 근육 한계 ±limit, 어깨는 짧은 날개가 앞에 닿도록 ±ShoulderLimit)</summary>
        static void Solve(float[] m, int[] vars, System.Func<float[]> residual, float reg, float limit = 1.2f, int iters = 40)
        {
            int n = vars.Length;
            var prior = vars.Select(v => m[v]).ToArray();
            float[] Eval() => residual().Concat(vars.Select((v, i) => (m[v] - prior[i]) * reg)).ToArray();
            float Cost(float[] r) { float c = 0; foreach (var x in r) c += x * x; return c; }
            var r0 = Eval(); float cost = Cost(r0), lam = 1e-3f;
            for (int it = 0; it < iters; it++)
            {
                var J = new float[n][];
                for (int j = 0; j < n; j++)
                {
                    float old = m[vars[j]]; m[vars[j]] = old + 0.01f;
                    var r1 = Eval(); m[vars[j]] = old;
                    J[j] = r1.Select((x, k) => (x - r0[k]) / 0.01f).ToArray();
                }
                bool better = false;
                for (int tries = 0; tries < 6 && !better; tries++)
                {
                    var A = new double[n, n + 1];
                    for (int i = 0; i < n; i++)
                    {
                        for (int j = 0; j < n; j++) for (int k = 0; k < r0.Length; k++) A[i, j] += J[i][k] * J[j][k];
                        A[i, i] += lam;
                        for (int k = 0; k < r0.Length; k++) A[i, n] -= J[i][k] * r0[k];
                    }
                    for (int c = 0; c < n; c++)     // 대칭 양의 정부호라 축 바꾸기 없이 소거
                        for (int i = 0; i < n; i++)
                            if (i != c) { double f = A[i, c] / A[c, c]; for (int j = c; j <= n; j++) A[i, j] -= f * A[c, j]; }
                    var keep = vars.Select(v => m[v]).ToArray();
                    for (int i = 0; i < n; i++) { float lim = HumanTrait.MuscleName[vars[i]].Contains("Shoulder") ? ShoulderLimit : limit; m[vars[i]] = Mathf.Clamp(keep[i] + (float)(A[i, n] / A[i, i]), -lim, lim); }
                    var rn = Eval(); float cn = Cost(rn);
                    if (cn < cost - 1e-9f) { better = true; r0 = rn; cost = cn; lam = Mathf.Max(1e-5f, lam * 0.3f); }
                    else { for (int i = 0; i < n; i++) m[vars[i]] = keep[i]; lam *= 5f; }
                }
                if (!better) break;
            }
        }

        const float ShoulderLimit = 2.5f;

        static int[] ArmMuscles(string side) => new[] { "Shoulder Down-Up", "Shoulder Front-Back", "Arm Down-Up", "Arm Front-Back", "Arm Twist In-Out",
            "Forearm Stretch", "Hand Down-Up", "Hand In-Out" }.Select(x => M(side + " " + x)).ToArray();

        /// <summary>
        /// 가슴을 chest 방향으로 세우고 머리는 정면, 두 날개는 총에 댄 자세를 푼다.
        /// Humanoid의 루트 방향은 골반과 어깨 위치로 정해져서, 어깨를 앞으로 내밀면 루트를 그대로 둬도 몸이 뒤로 젖혀진다
        /// → 푼 다음 가슴 각도·골반 자리를 재서 루트(t, q)를 되돌리고 다시 풀기를 몇 번 되풀이한다
        /// </summary>
        static void SolveStance(Rig rig, float[] m, ref Vector3 t, ref Quaternion q, Quaternion chest, WeaponPose g, Vector3 at, float pitchDown)
        {
            rig.Apply(m, t, q);
            var hips = rig.At("Hips");
            for (int i = 0; i < 5; i++)
            {
                SolveUpper(rig, m, t, q, g, at, pitchDown);
                rig.Apply(m, t, q);
                q = chest * Quaternion.Inverse(rig.Chest) * q;
                rig.Apply(m, t, q);
                t += (hips - rig.At("Hips")) / (GameHeight * rig.HumanScale);
            }
            SolveUpper(rig, m, t, q, g, at, pitchDown);
        }

        /// <summary>
        /// 루트(t, q)는 그대로 두고 머리는 정면, 두 날개는 총에: 오른손 = at(총 축), 왼손 = 총 왼옆면 Fore만큼 앞, 날개 끝은 총 아래로 감는다
        /// </summary>
        static void SolveUpper(Rig rig, float[] m, Vector3 t, Quaternion q, WeaponPose g, Vector3 at, float pitchDown)
        {
            void Put() => rig.Apply(m, t, q);
            Solve(m, new[] { "Neck Turn Left-Right", "Head Turn Left-Right", "Neck Nod Down-Up", "Head Nod Down-Up" }.Select(M).ToArray(),
                () => { Put(); var f = rig.HeadForward; return new[] { f.x, f.y }; }, 0.05f);
            var size = Blockov.Game.CharacterView.GunSize(g.Weapon);
            var rot = Quaternion.Euler(pitchDown, 0, 0);
            Vector3 dir = rot * Vector3.forward, up = rot * Vector3.up, right = Vector3.right;
            Vector3 rHand = at, rTip = at + dir * 0.10f - up * (size.y * 0.5f);
            Vector3 lHand = at + dir * g.Fore - right * (size.x * 0.5f - 0.03f) - up * (size.y * 0.25f);
            Vector3 lTip = at + dir * (g.Fore + 0.05f) - up * (size.y * 0.5f + 0.01f);
            float[] R(Vector3 hand, Vector3 tip, string h, Transform tipBone, float wTip)
            {
                Put();
                Vector3 a = rig.At(h) - hand, b = (rig.At(tipBone) - tip) * wTip;
                return new[] { a.x, a.y, a.z, b.x, b.y, b.z };
            }
            Solve(m, ArmMuscles("Right"), () => R(rHand, rTip, "RightHand", rig.RTip, 0.4f), 0.01f);
            Solve(m, ArmMuscles("Left"), () => R(lHand, lTip, "LeftHand", rig.LTip, 0.8f), 0.01f);
        }

        /// <summary>무기 묶음 클립 (BuildWeaponClips 결과의 순서)</summary>
        static readonly string[] ClipKinds = { "Idle", "AimIdle", "Walk_Forward", "Walk_Backward", "Walk_Left", "Walk_Right", "Fire", "Jump",
            "Walk_Forward_Left", "Walk_Forward_Right", "Walk_Backward_Left", "Walk_Backward_Right", "Stow" };

        /// <summary>이동 블렌드에서의 자리 (단위 벡터: x 오른쪽, y 앞)</summary>
        static Vector2 WalkDir(string kind) => new Vector2(kind.EndsWith("Left") ? -1 : kind.EndsWith("Right") ? 1 : 0,
            kind.Contains("Forward") ? 1 : kind.Contains("Backward") ? -1 : 0).normalized;

        /// <summary>무기 묶음 클립을 굽는다. standClip = Rifle_Idle (곧게 선 자세), walk(방향) = Mixamo 걷기 원본</summary>
        static AnimationClip[] BuildWeaponClips(WeaponPose g, AnimationClip standClip, System.Func<string, AnimationClip> walk, Avatar avatar)
        {
            var kinds = ClipKinds;
            var outClips = new AnimationClip[kinds.Length];
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if (standClip == null || prefab == null) return outClips;
            if (!AssetDatabase.IsValidFolder(WeaponClipDir)) AssetDatabase.CreateFolder(Dir, "Weapons");
            string PathOf(int i) => $"{WeaponClipDir}/Penguin_{g.Name}_{kinds[i]}.anim";
            using (var rig = new Rig(prefab, avatar))
            {
                var stand = new Source(standClip);
                stand.At(0f, out var m0, out var t0, out var q0);
                foreach (var n in new[] { "Spine", "Chest", "UpperChest" }) { m0[M(n + " Left-Right")] = 0; m0[M(n + " Twist Left-Right")] = 0; }
                foreach (var n in new[] { "Neck", "Head" }) { m0[M(n + " Tilt Left-Right")] = 0; m0[M(n + " Turn Left-Right")] = 0; }
                Quaternion bladeQ = Quaternion.AngleAxis(g.Blade, Vector3.up);

                // 정지 두 가지: 원본의 숨쉬기(첫 프레임에서 달라진 만큼)를 몸에만 얹는다 (팔은 고정 → 총을 놓지 않는다)
                AnimationClip Still(int kind, Vector3 at, float down, Quaternion turn, float sway)
                {
                    var m = (float[])m0.Clone();
                    var ts = t0; var qs = q0;
                    SolveStance(rig, m, ref ts, ref qs, turn, g, at, down);
                    rig.Apply(m, ts, qs);
                    ts.y -= rig.MinY() / rig.HumanScale;        // 발바닥 = 바닥
                    int n = Mathf.Max(2, Mathf.RoundToInt(stand.Length * 4f));
                    var frames = new List<Frame>();
                    for (int i = 0; i <= n; i++)
                    {
                        stand.At(i == n ? 0f : stand.Length * i / n, out var mt, out var tt, out var qt);
                        var mm = (float[])m.Clone();
                        for (int k = 0; k < mm.Length; k++)
                        {
                            string name = HumanTrait.MuscleName[k];
                            if (name.StartsWith("Spine") || name.StartsWith("Chest") || name.StartsWith("UpperChest") || name.StartsWith("Neck") || name.StartsWith("Head") || name.Contains("Leg") || name.Contains("Foot"))
                                mm[k] += (mt[k] - stand.First[k]) * sway;
                        }
                        frames.Add(new Frame { T = stand.Length * i / n, M = mm, P = ts + (tt - t0) * sway, Q = Quaternion.Slerp(Quaternion.identity, qt * Quaternion.Inverse(q0), sway) * qs });
                    }
                    return WriteClip(PathOf(kind), frames, true);
                }
                float low = Blockov.Game.CharacterModel.LowPitch[g.Pose];
                outClips[0] = Still(0, g.LowAt, low, Quaternion.identity, 1f);
                outClips[1] = Still(1, g.AimAt, 0f, bladeQ, 0.4f);

                for (int i = 0; i < kinds.Length; i++)
                {
                    if (!kinds[i].StartsWith("Walk_")) continue;
                    var w = walk(kinds[i].Substring(5));
                    // 앞으로 숙이기: 뒤로 갈 때는 곧게
                    if (w != null) outClips[i] = WriteClip(PathOf(i), WalkFrames(rig, g, w, m0, t0, q0, WalkDir(kinds[i]).y < -0.1f ? 0f : g.Lean), true);
                }

                // 무기 교체 때 총을 내린 자세 (두 날개는 총을 잡은 채 배 앞 아래로)
                var ms = (float[])m0.Clone(); var tst = t0; var qst = q0;
                SolveStance(rig, ms, ref tst, ref qst, Quaternion.identity, g, new Vector3(0.05f, 0.76f, 0.40f), Blockov.Game.CharacterModel.StowPitch);
                outClips[System.Array.IndexOf(kinds, "Stow")] = WriteClip(PathOf(System.Array.IndexOf(kinds, "Stow")),
                    new List<Frame> { new Frame { T = 0f, M = ms, P = tst, Q = qst }, new Frame { T = 0.1f, M = ms, P = tst, Q = qst } }, true);

                // 반동: 조준 자세 → 총이 뒤로 밀리고 총구 쪽 몸이 젖혀짐 → 조준 자세 (더하기 레이어, 기준 = 첫 프레임)
                var ma = (float[])m0.Clone();
                var ta = t0; var qa = q0;
                SolveStance(rig, ma, ref ta, ref qa, bladeQ, g, g.AimAt, 0f);
                rig.Apply(ma, ta, qa);
                var hold = rig.At("RightHand");     // 실제로 닿은 오른손 자리에서 뒤로 민다
                var mk = (float[])ma.Clone();
                mk[M("Spine Front-Back")] += g.Kick * 1.2f;
                SolveUpper(rig, mk, ta, qa, g, hold + new Vector3(0, g.Kick * 0.3f, -g.Kick), 0f);
                Frame F(float t, float[] m) => new Frame { T = t, M = m, P = ta, Q = qa };
                outClips[6] = WriteClip(PathOf(6), new List<Frame> { F(0f, ma), F(0.05f, mk), F(0.267f, ma) }, false);
                var st = AnimationUtility.GetAnimationClipSettings(outClips[6]);
                st.hasAdditiveReferencePose = true;
                st.additiveReferencePoseClip = outClips[6];
                st.additiveReferencePoseTime = 0f;
                AnimationUtility.SetAnimationClipSettings(outClips[6], st);

                // 점프 (체공 0.86초, 높이는 이동 코드가 정한다): 총을 겨눈 채 다리만 — 박차며 뻗고 → 오므리고 → 착지
                float[] Legs(float swing, float knee, float foot) { var m = (float[])ma.Clone(); foreach (var sd in new[] { "Left", "Right" })
                    { m[M(sd + " Upper Leg Front-Back")] = m0[M(sd + " Upper Leg Front-Back")] + swing; m[M(sd + " Lower Leg Stretch")] = m0[M(sd + " Lower Leg Stretch")] + knee; m[M(sd + " Foot Up-Down")] = m0[M(sd + " Foot Up-Down")] + foot; } return m; }
                Frame J(float t, float[] m, float leanDeg) => new Frame { T = t, M = m, P = ta, Q = Quaternion.AngleAxis(leanDeg, Vector3.right) * qa };
                outClips[7] = WriteClip(PathOf(7), new List<Frame> { J(0f, ma, 0f), J(0.12f, Legs(0.25f, 0.2f, -0.6f), 6f), J(0.42f, Legs(-0.45f, -0.6f, 0.1f), 3f),
                    J(0.72f, Legs(-0.1f, 0f, 0f), 0f), J(0.86f, ma, 0f) }, false);
            }
            return outClips;
        }

        /// <summary>
        /// 투척 클립 [0] 준비 (팔을 아래로 돌려 뒤로 젖힘, 0.3초) [1] 던지기 (ThrowReleaseSeconds에 손을 놓음).
        /// 원본(Mixamo Grenade_Throw)의 어깨 → 손 방향과 뻗은 정도를 원본 뼈대에서 읽어 펭귄 날개로 푼다. 몸 비틀기는 원본의 70%, 고개는 정면
        /// </summary>
        static AnimationClip[] BuildThrowClips(AnimationClip src, AnimationClip standClip, Avatar avatar)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if (src == null || standClip == null || prefab == null) return null;
            const float SwingFrom = 1.26f, Cocked = 1.86f, Release = 2.01f, End = 2.42f, ReadySeconds = 0.3f;     // 원본 시각 (초)
            var own = (GameObject)Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GetAssetPath(src)));
            own.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                using (var rig = new Rig(prefab, avatar))
                {
                    Transform B(string b) => own.GetComponentsInChildren<Transform>().First(x => x.name == b || x.name.EndsWith(":" + b));
                    float Len(System.Func<string, Vector3> at, string s) => (at(s + "ForeArm") - at(s + "Arm")).magnitude + (at(s + "Hand") - at(s + "ForeArm")).magnitude;
                    float reachSrc = Len(x => B(x).position, "Right"), reach = Len(x => rig.At(x), "Right");
                    var source = new Source(src);
                    new Source(standClip).At(0f, out var m0, out var t0, out var q0);
                    foreach (var n in new[] { "Spine", "Chest", "UpperChest" }) { m0[M(n + " Left-Right")] = 0; m0[M(n + " Twist Left-Right")] = 0; }
                    foreach (var n in new[] { "Neck", "Head" }) { m0[M(n + " Tilt Left-Right")] = 0; m0[M(n + " Turn Left-Right")] = 0; }

                    rig.Apply(m0, t0, q0);
                    var hipsR = rig.Hips.rotation; var hipsP = rig.At("Hips");
                    Frame At(float srcT, float t)
                    {
                        src.SampleAnimation(own, srcT);
                        own.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                        var sh = B("RightArm").position - B("LeftArm").position;
                        float yaw = Mathf.Atan2(-sh.z, sh.x) * Mathf.Rad2Deg * 0.7f;     // + = 오른쪽 어깨가 뒤로
                        var m = (float[])m0.Clone();
                        source.At(srcT, out var ms, out _, out _);
                        foreach (var s in new[] { "Left", "Right" }) foreach (int k in ArmMuscles(s)) m[k] = Mathf.Clamp(ms[k], -1f, 1f);
                        // 게임에서는 골반·다리가 Base 레이어에 고정되고 상체만 덮인다 → 골반을 선 자세에 고정해 놓고 푼다
                        // (Humanoid 루트는 골반·어깨의 평균이라 루트를 고정하면 어깨를 움직일 때 골반이 반대로 돌아간다)
                        void Put()
                        {
                            rig.Apply(m, t0, q0);
                            var q = hipsR * Quaternion.Inverse(rig.Hips.rotation) * q0;
                            rig.Apply(m, t0, q);
                            rig.Apply(m, t0 + (hipsP - rig.At("Hips")) / (GameHeight * rig.HumanScale), q);
                        }
                        var want = new Dictionary<string, Vector3>();
                        // 몸통과 팔이 서로 밀어내므로 번갈아 다시 푼다
                        for (int it = 0; it < 3; it++)
                        {
                            Solve(m, new[] { "Spine Twist Left-Right", "Chest Twist Left-Right", "UpperChest Twist Left-Right", "Spine Front-Back", "Chest Front-Back", "Spine Left-Right", "Chest Left-Right" }.Select(M).ToArray(),
                                () => { Put(); var f = rig.Chest * Vector3.forward; var x = rig.Chest * Vector3.right; return new[] { Mathf.Atan2(f.x, f.z) - yaw * Mathf.Deg2Rad, f.y, x.y }; }, 0.01f);
                            foreach (var s in new[] { "Left", "Right" })
                            {
                                Put();
                                want[s] = rig.At(s + "Arm") + (B(s + "Hand").position - B(s + "Arm").position) / reachSrc * reach;
                                Solve(m, ArmMuscles(s), () => { Put(); var d = rig.At(s + "Hand") - want[s]; return new[] { d.x, d.y, d.z }; }, 0.05f, 1.2f, 15);
                            }
                        }
                        Solve(m, new[] { "Neck Turn Left-Right", "Head Turn Left-Right", "Neck Nod Down-Up", "Head Nod Down-Up" }.Select(M).ToArray(),
                            () => { Put(); var f = rig.HeadForward; return new[] { f.x, f.y }; }, 0.05f);
                        return new Frame { T = t, M = m, P = t0, Q = q0 };
                    }
                    var ready = new List<Frame>(); var thr = new List<Frame>();
                    for (int i = 0; i <= 8; i++) ready.Add(At(Mathf.Lerp(SwingFrom, Cocked, i / 8f), ReadySeconds * i / 8f));
                    float rel = Blockov.Game.CharacterModel.ThrowReleaseSeconds, end = Blockov.Game.CharacterModel.ThrowSeconds;
                    for (int i = 0; i <= 4; i++) thr.Add(At(Mathf.Lerp(Cocked, Release, i / 4f), rel * i / 4f));
                    for (int i = 1; i <= 8; i++) thr.Add(At(Mathf.Lerp(Release, End, i / 8f), Mathf.Lerp(rel, end, i / 8f)));
                    return new[] { WriteClip(WeaponClipDir + "/Penguin_ThrowReady.anim", ready, false), WriteClip(WeaponClipDir + "/Penguin_Throw.anim", thr, false) };
                }
            }
            finally { Object.DestroyImmediate(own); }
        }

        /// <summary>걷기 한 바퀴: 발 자취만 원본에서, 몸은 곧게. 드는 발의 반대쪽으로 살짝 뒤뚱(최대 3°)</summary>
        static List<Frame> WalkFrames(Rig rig, WeaponPose g, AnimationClip walk, float[] m0, Vector3 t0, Quaternion q0, float lean)
        {
            // 걸음 폭·발 들기는 원본 크기와 관계없이 펭귄 다리에 맞춘다 (화면 기준 m). Drop = 뻗은 발이 바닥에 닿게 몸을 낮추는 만큼
            const float MaxStride = 0.15f, MaxLift = 0.08f, Waddle = 3f, Drop = 0.03f;
            var src = new Source(walk);
            int n = Mathf.Max(8, Mathf.RoundToInt(src.Length * 24f));
            Vector3[] l = new Vector3[n], r = new Vector3[n];
            // 발 자취는 원본 파일의 뼈대에서 읽는다 (다리가 짧은 펭귄에게 입힌 뒤 읽으면 발 높이가 뭉개져 디딘 발·든 발이 뒤바뀐다)
            var own = (GameObject)Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GetAssetPath(walk)));
            own.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                Transform B(string b) => own.GetComponentsInChildren<Transform>().First(x => x.name == b || x.name.EndsWith(":" + b));
                Transform hips = B("Hips"), lf = B("LeftFoot"), rf = B("RightFoot");
                void Sample(float t) { walk.SampleAnimation(own, t); own.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); }
                // 실제로 나아가는 클립(In Place 아님)이면 나아간 만큼 뺀다 → 제자리
                Sample(0f); var from = hips.position; Sample(src.Length); var drift = hips.position - from; drift.y = 0;
                for (int i = 0; i < n; i++)
                {
                    Sample(src.Length * i / n);
                    l[i] = lf.position - drift * ((float)i / n); r[i] = rf.position - drift * ((float)i / n);
                }
            }
            finally { Object.DestroyImmediate(own); }
            // 박자 맞추기: 왼발을 가장 높이 드는 때를 클립의 처음으로 → 방향·무기를 섞어도 두 발이 같은 박자로 움직인다
            float c1 = 0, s1 = 0;
            for (int i = 0; i < n; i++) { float a = 2f * Mathf.PI * i / n, d = l[i].y - r[i].y; c1 += d * Mathf.Cos(a); s1 += d * Mathf.Sin(a); }
            int shift = Mathf.RoundToInt(Mathf.Repeat(Mathf.Atan2(s1, c1) / (2f * Mathf.PI), 1f) * n) % n;
            l = l.Skip(shift).Concat(l.Take(shift)).ToArray();
            r = r.Skip(shift).Concat(r.Take(shift)).ToArray();
            Vector3 Mean(Vector3[] a) { var c = Vector3.zero; foreach (var v in a) c += v; return c / a.Length; }
            Vector3 lm = Mean(l), rm = Mean(r);
            float lMin = l.Min(v => v.y), rMin = r.Min(v => v.y), max = 1e-3f, liftMax = 1e-3f;
            for (int i = 0; i < n; i++)
            {
                foreach (var d in new[] { l[i] - lm, r[i] - rm }) max = Mathf.Max(max, new Vector2(d.x, d.z).magnitude);
                liftMax = Mathf.Max(liftMax, l[i].y - lMin, r[i].y - rMin);
            }
            float k = MaxStride / max, lift = MaxLift / liftMax;

            var body = Quaternion.AngleAxis(g.Blade, Vector3.up);
            var leanQ = Quaternion.AngleAxis(lean, Vector3.right);
            rig.Apply(m0, t0, q0);
            Vector3 l0 = rig.At("LeftFoot"), r0 = rig.At("RightFoot");
            float toe = rig.At("LeftToeBase").y - l0.y;     // 발바닥을 바닥과 나란히 두는 기준 (발끝 − 발목 높이)
            float footY = (l0.y + r0.y) * 0.5f, side = (r0.x - l0.x) * 0.5f;
            var arms = (float[])m0.Clone();
            var tw = t0; var qw = q0;
            SolveStance(rig, arms, ref tw, ref qw, leanQ * body, g, g.AimAt, 0f);
            tw.y -= Drop / (GameHeight * rig.HumanScale);

            int[] Leg(string s) => new[] { "Upper Leg Front-Back", "Upper Leg In-Out", "Lower Leg Stretch", "Foot Up-Down" }.Select(x => M(s + " " + x)).ToArray();
            float[] Foot(string s, Vector3 want) { var f = rig.At(s + "Foot"); var d = f - want; return new[] { d.x, d.y, d.z, rig.At(s + "ToeBase").y - f.y - toe }; }
            var frames = new List<Frame>();
            var prev = arms;
            for (int i = 0; i < n; i++)
            {
                float ll = Mathf.Max(0, l[i].y - lMin), rl = Mathf.Max(0, r[i].y - rMin);
                var q = Quaternion.AngleAxis((rl - ll) / liftMax * Waddle, Vector3.forward) * qw;     // +z 회전 = 왼쪽으로 기움
                var m = (float[])prev.Clone();
                Vector3 lt = new Vector3(-side + (l[i].x - lm.x) * k, footY + ll * lift, (l[i].z - lm.z) * k);
                Vector3 rt = new Vector3(side + (r[i].x - rm.x) * k, footY + rl * lift, (r[i].z - rm.z) * k);
                Solve(m, Leg("Left"), () => { rig.Apply(m, tw, q); return Foot("Left", lt); }, 0.01f, 1.6f, 40);
                Solve(m, Leg("Right"), () => { rig.Apply(m, tw, q); return Foot("Right", rt); }, 0.01f, 1.6f, 40);
                rig.Apply(m, tw, q);
                float lo = rig.MinY();
                var p = tw; p.y -= lo / rig.HumanScale;
                frames.Add(new Frame { T = (float)i / n, M = m, P = p, Q = q });      // 원본 길이와 관계없이 1초 한 바퀴 → 재생 속도가 곧 초당 바퀴 수
                prev = m;
            }
            var first = frames[0];
            frames.Add(new Frame { T = 1f, M = first.M, P = first.P, Q = first.Q });
            return frames;
        }

        struct Frame { public float T; public float[] M; public Vector3 P; public Quaternion Q; }

        /// <summary>원본 클립에서 시각 t의 근육값·루트를 읽는다</summary>
        sealed class Source
        {
            readonly AnimationCurve[] _m = new AnimationCurve[HumanTrait.MuscleCount];
            readonly AnimationCurve[] _r = new AnimationCurve[7];
            public readonly float Length;
            public readonly float[] First;
            public Source(AnimationClip c)
            {
                Length = c.length;
                var by = new Dictionary<string, AnimationCurve>();
                foreach (var b in AnimationUtility.GetCurveBindings(c)) by[b.propertyName] = AnimationUtility.GetEditorCurve(c, b);
                AnimationCurve Get(string n) => by.TryGetValue(n, out var x) ? x : null;
                for (int i = 0; i < _m.Length; i++) _m[i] = Get(CurveName(HumanTrait.MuscleName[i]));
                string[] rn = { "RootT.x", "RootT.y", "RootT.z", "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" };
                for (int i = 0; i < 7; i++) _r[i] = Get(rn[i]);
                At(0f, out First, out _, out _);
            }
            public void At(float t, out float[] m, out Vector3 p, out Quaternion q)
            {
                m = _m.Select(c => c != null ? c.Evaluate(t) : 0f).ToArray();
                float R(int i) => _r[i] != null ? _r[i].Evaluate(t) : (i == 1 || i == 6 ? 1f : 0f);
                p = new Vector3(R(0), R(1), R(2));
                q = new Quaternion(R(3), R(4), R(5), R(6)).normalized;
            }
        }

        static AnimationClip WriteClip(string path, List<Frame> frames, bool loop)
        {
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (clip == null) { clip = new AnimationClip(); AssetDatabase.CreateAsset(clip, path); }
            clip.ClearCurves();
            clip.name = Path.GetFileNameWithoutExtension(path);
            for (int i = 1; i < frames.Count; i++)
                if (Quaternion.Dot(frames[i].Q, frames[i - 1].Q) < 0) { var f = frames[i]; f.Q = new Quaternion(-f.Q.x, -f.Q.y, -f.Q.z, -f.Q.w); frames[i] = f; }
            void Put(string prop, System.Func<Frame, float> v)
            {
                float first = v(frames[0]);
                AnimationCurve c;
                if (frames.All(f => Mathf.Abs(v(f) - first) < 1e-4f)) c = AnimationCurve.Constant(0, frames[frames.Count - 1].T, first);   // 안 움직이면 키 2개
                else
                {
                    c = new AnimationCurve(frames.Select(f => new Keyframe(f.T, v(f))).ToArray());
                    for (int i = 0; i < c.length; i++)
                    {
                        AnimationUtility.SetKeyLeftTangentMode(c, i, AnimationUtility.TangentMode.ClampedAuto);
                        AnimationUtility.SetKeyRightTangentMode(c, i, AnimationUtility.TangentMode.ClampedAuto);
                    }
                }
                Set(clip, prop, c);
            }
            for (int k = 0; k < HumanTrait.MuscleCount; k++) { int kk = k; Put(CurveName(HumanTrait.MuscleName[k]), f => f.M[kk]); }
            Put("RootT.x", f => f.P.x); Put("RootT.y", f => f.P.y); Put("RootT.z", f => f.P.z);
            Put("RootQ.x", f => f.Q.x); Put("RootQ.y", f => f.Q.y); Put("RootQ.z", f => f.Q.z); Put("RootQ.w", f => f.Q.w);
            BakeRoot(clip, loop);
            EditorUtility.SetDirty(clip);
            return clip;
        }

        static bool Configure(ModelImporter mi, string name)
        {
            bool changed = false;
            if (mi.animationType != ModelImporterAnimationType.Human) { mi.animationType = ModelImporterAnimationType.Human; changed = true; }
            if (mi.avatarSetup != ModelImporterAvatarSetup.CreateFromThisModel)
            {
                mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                mi.sourceAvatar = null;
                // 복사해 두었던 지금 펭귄의 뼈 대응·기본 자세를 비운다 → 가져올 때 이 파일의 뼈대로 자동 대응 (mixamorig 이름, T 자세)
                var hd = mi.humanDescription;
                hd.human = new HumanBone[0];
                hd.skeleton = new SkeletonBone[0];
                mi.humanDescription = hd;
                mi.autoGenerateAvatarMappingIfUnspecified = true;
                changed = true;
            }
            if (mi.materialImportMode != ModelImporterMaterialImportMode.None) { mi.materialImportMode = ModelImporterMaterialImportMode.None; changed = true; }
            if (!mi.importAnimation) { mi.importAnimation = true; changed = true; }

            bool loop = Loops.Contains(name) || name.Contains("_Walk_"), additive = Additives.Contains(name);
            var cur = mi.clipAnimations;
            var defs = mi.defaultClipAnimations;
            string take = defs.Length > 0 ? defs[0].takeName : null;     // Mixamo = "mixamo.com", Blender = "Scene" 등
            bool ok = cur.Length == 1 && cur[0].name == name && cur[0].loopTime == loop && (take == null || cur[0].takeName == take)
                      && cur[0].lockRootRotation && cur[0].lockRootHeightY && cur[0].lockRootPositionXZ
                      && cur[0].keepOriginalOrientation && cur[0].keepOriginalPositionY && cur[0].keepOriginalPositionXZ
                      && cur[0].hasAdditiveReferencePose == additive;
            if (!ok)
            {
                if (defs.Length == 0) return changed;
                var c = defs[0];
                c.name = name;
                c.loopTime = loop;
                c.loopPose = false;
                c.lockRootRotation = true; c.keepOriginalOrientation = true;     // 제자리: 루트 움직임을 모두 포즈에 굽는다
                c.lockRootHeightY = true; c.keepOriginalPositionY = true;
                c.lockRootPositionXZ = true; c.keepOriginalPositionXZ = true;
                c.hasAdditiveReferencePose = additive;
                c.additiveReferencePoseFrame = c.firstFrame;
                mi.clipAnimations = new[] { c };
                changed = true;
            }
            return changed;
        }

        static AnimatorStateTransition Go(AnimatorState from, AnimatorState to, float dur)
        {
            var t = from.AddTransition(to);
            t.hasExitTime = false;
            t.duration = dur;
            return t;
        }

        static AnimatorStateTransition Exit(AnimatorState from, AnimatorState to, float exitTime, float dur)
        {
            var t = from.AddTransition(to);
            t.hasExitTime = true;
            t.exitTime = exitTime;
            t.duration = dur;
            return t;
        }

        static AnimatorStateTransition Any(AnimatorStateMachine sm, AnimatorState to, float dur)
        {
            var t = sm.AddAnyStateTransition(to);
            t.hasExitTime = false;
            t.duration = dur;
            t.canTransitionToSelf = false;
            return t;
        }
    }
}
