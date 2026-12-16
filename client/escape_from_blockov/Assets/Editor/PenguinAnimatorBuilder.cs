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
    ///  1) Resources/Characters/Penguin/Anims/*.fbx 가져오기 설정: Humanoid, 펭귄 아바타 복사, 클립 이름 = 파일 이름(Penguin_ 뺌),
    ///     반복 여부, 루트 움직임은 모두 포즈에 굽기(제자리, 위치는 서버가 정함)
    ///  2) 상체 마스크(PenguinUpperBody.mask)와 Animator 컨트롤러(PenguinAnimator.controller)를 코드로 만든다
    ///     - Base: Move(2D 방향 블렌드: 정지 + Walk 4방향, 속도 MoveSpeed; 정지 = AimBlend로 Rifle_Idle ↔ 조준 대기) / Jump(트리거) / Death(Dead)
    ///     - Upper(상체 덮어쓰기): Relaxed(Rifle_Idle, 쿼터뷰) ↔ Aim(조준 대기, 숄더뷰; 사이에 Down_To_Aim·Aim_To_Down),
    ///       Fire(Firing_Rifle 한 번 = 한 발, Shot 트리거마다 처음부터, 속도 FireSpeed), Swap(Grab_Rifle), Hit, Death
    ///     - Base 슬라이딩(v17, 2026-12-17): Sliding이 켜지면 SlideDive(철퍼덕 엎드리기, 1회) → SlideLoop(배로 미끄러지기, 반복)
    ///       → 꺼지면 SlideGetUp(일어나기, 1회) → Move. 세 클립은 이 빌더가 근육값으로 만든다(Penguin_Slide_*.anim, 직접 고치지 말 것).
    ///       몸을 눕히는 것도 클립(Root 회전·높이)이 한다 — 각 키의 높이는 모델을 실제로 그 자세로 놓아 보고 배·발이 바닥에 닿게 맞춘다.
    ///       세 상태의 태그 = "Slide": 그동안 CharacterModel이 Upper 레이어 무게를 0으로 내려 팔·머리까지 Base 클립이 맡는다
    ///     - 조준 대기 = Rifle_Aiming_Idle (Down_To_Aim·Firing_Rifle과 같은 소총 팩), 없으면 Idle_Aiming
    ///       (Idle_Aiming은 다른 팩이라 Down_To_Aim 끝 자세와 팔이 크게 달라 전환 끝에 튄다)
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
        const string ControllerPath = Dir + "/PenguinAnimator.controller";
        const string MaskPath = Dir + "/PenguinUpperBody.mask";
        const string SelfPath = "Assets/Editor/PenguinAnimatorBuilder.cs";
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
            if (Directory.Exists(AnimDir))
                foreach (var f in Directory.GetFiles(AnimDir, "*.fbx"))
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
                    if (p.StartsWith(Dir + "/") && p.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase)) { Schedule(); return; }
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
                return "[PenguinAnimator] Penguin.fbx 아바타가 유효한 Humanoid가 아님 → 모델 Rig 설정(Humanoid) 확인";

            // 1) 클립 가져오기 설정
            var clips = new Dictionary<string, AnimationClip>();
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { AnimDir }))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (!(AssetImporter.GetAtPath(p) is ModelImporter mi)) continue;
                string name = Path.GetFileNameWithoutExtension(p).Replace("Penguin_", "");
                // 모델(아바타)을 바꿨을 수 있으니 메뉴로 만들 때는 항상 다시 가져온다 (클립 13개, 금방)
                if (Configure(mi, name, avatar)) mi.SaveAndReimport();
                else AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate);
                var clip = AssetDatabase.LoadAllAssetsAtPath(p).OfType<AnimationClip>()
                    .FirstOrDefault(c => !c.name.StartsWith("__preview__"));
                if (clip != null) clips[name] = clip;
            }
            AnimationClip C(string n) => clips.TryGetValue(n, out var c) ? c : null;
            string aimIdle = C("Rifle_Aiming_Idle") != null ? "Rifle_Aiming_Idle" : "Idle_Aiming";

            // 2) 상체 마스크: 팔·손·머리만. 척추(Body)는 넣지 않는다 — 골반은 Base에서 오는데 클립마다 골반 방향이 달라
            //    (조준 계열은 약 35° 옆으로 선 자세, Rifle_Idle은 정면) 척추까지 덮어쓰면 몸이 꼬인다
            var mask = AssetDatabase.LoadAssetAtPath<AvatarMask>(MaskPath);
            if (mask == null) { mask = new AvatarMask(); AssetDatabase.CreateAsset(mask, MaskPath); }
            for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
                mask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, false);
            foreach (var part in new[] { AvatarMaskBodyPart.Head, AvatarMaskBodyPart.LeftArm,
                         AvatarMaskBodyPart.RightArm, AvatarMaskBodyPart.LeftFingers, AvatarMaskBodyPart.RightFingers })
                mask.SetHumanoidBodyPartActive(part, true);
            EditorUtility.SetDirty(mask);

            // 2-1) 슬라이딩 클립 3개 (기준 자세 = Rifle_Idle 첫 프레임)
            var slide = BuildSlideClips(C("Rifle_Idle"), avatar);

            // 3) 컨트롤러 (다시 만들 때 예전 것은 휴지통으로)
            if (File.Exists(ControllerPath)) AssetDatabase.MoveAssetToTrash(ControllerPath);
            var ctrl = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
            ctrl.AddParameter("MoveX", AnimatorControllerParameterType.Float);
            ctrl.AddParameter("MoveZ", AnimatorControllerParameterType.Float);
            ctrl.AddParameter(new AnimatorControllerParameter { name = "MoveSpeed", type = AnimatorControllerParameterType.Float, defaultFloat = 1f });
            ctrl.AddParameter("Aiming", AnimatorControllerParameterType.Bool);
            ctrl.AddParameter("AimBlend", AnimatorControllerParameterType.Float);
            ctrl.AddParameter("Firing", AnimatorControllerParameterType.Bool);
            ctrl.AddParameter("Shot", AnimatorControllerParameterType.Trigger);
            ctrl.AddParameter(new AnimatorControllerParameter { name = "FireSpeed", type = AnimatorControllerParameterType.Float, defaultFloat = 1f });
            ctrl.AddParameter("Dead", AnimatorControllerParameterType.Bool);
            ctrl.AddParameter("Jump", AnimatorControllerParameterType.Trigger);
            ctrl.AddParameter("Hit", AnimatorControllerParameterType.Trigger);
            ctrl.AddParameter("Swap", AnimatorControllerParameterType.Trigger);
            ctrl.AddParameter("Sliding", AnimatorControllerParameterType.Bool);

            // Base: 이동·점프·사망
            var sm = ctrl.layers[0].stateMachine;
            var move = ctrl.CreateBlendTreeInController("Move", out var tree, 0);
            tree.blendType = BlendTreeType.SimpleDirectional2D;
            tree.blendParameter = "MoveX";
            tree.blendParameterY = "MoveZ";
            tree.useAutomaticThresholds = false;
            void Child(string n, float x, float z) { if (C(n) != null) tree.AddChild(C(n), new Vector2(x, z)); }
            // 정지 = 1D 블렌드 (AimBlend 0 Rifle_Idle → 1 조준 대기)
            var idle = new BlendTree
            {
                name = "Idle", blendType = BlendTreeType.Simple1D, blendParameter = "AimBlend",
                useAutomaticThresholds = false, hideFlags = HideFlags.HideInHierarchy,
            };
            AssetDatabase.AddObjectToAsset(idle, ctrl);
            if (C("Rifle_Idle") != null) idle.AddChild(C("Rifle_Idle"), 0f);
            if (C(aimIdle) != null) idle.AddChild(C(aimIdle), 1f);
            tree.AddChild(idle, Vector2.zero);
            Child("Walk_Forward", 0, 1);
            Child("Walk_Backward", 0, -1);
            Child("Walk_Left", -1, 0);
            Child("Walk_Right", 1, 0);
            move.speedParameterActive = true;
            move.speedParameter = "MoveSpeed";
            sm.defaultState = move;

            var jump = sm.AddState("Jump", new Vector3(300, 120));
            jump.motion = C("Jump_Up");
            var bDeath = sm.AddState("Death", new Vector3(300, 220));
            bDeath.motion = C("Death");

            Go(move, jump, 0.05f).AddCondition(AnimatorConditionMode.If, 0, "Jump");
            Exit(jump, move, 0.9f, 0.15f);
            Any(sm, bDeath, 0.1f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
            Go(bDeath, move, 0.2f).AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");

            // 슬라이딩: 엎드리기 → 루프 → 일어나기 (사망은 Any State가 먼저)
            if (slide != null)
            {
                var sDive = sm.AddState("SlideDive", new Vector3(550, 0)); sDive.motion = slide[0]; sDive.tag = "Slide";
                var sLoop = sm.AddState("SlideLoop", new Vector3(800, 0)); sLoop.motion = slide[1]; sLoop.tag = "Slide";
                var sUp = sm.AddState("SlideGetUp", new Vector3(675, 120)); sUp.motion = slide[2]; sUp.tag = "Slide";
                Go(move, sDive, 0.05f).AddCondition(AnimatorConditionMode.If, 0, "Sliding");
                Go(jump, sDive, 0.08f).AddCondition(AnimatorConditionMode.If, 0, "Sliding");
                // 엎드리는 도중 손을 떼도 배가 바닥에 닿은 뒤(75%)에 일어난다
                var diveUp = Exit(sDive, sUp, 0.75f, 0.08f); diveUp.AddCondition(AnimatorConditionMode.IfNot, 0, "Sliding");
                Exit(sDive, sLoop, 0.97f, 0.03f);
                Go(sLoop, sUp, 0.06f).AddCondition(AnimatorConditionMode.IfNot, 0, "Sliding");
                Go(sUp, sDive, 0.08f).AddCondition(AnimatorConditionMode.If, 0, "Sliding");
                Exit(sUp, move, 0.92f, 0.08f);
            }

            // Upper: 총 자세 (상체 마스크, 덮어쓰기)
            var up = new AnimatorStateMachine { name = "Upper", hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(up, ctrl);
            ctrl.AddLayer(new AnimatorControllerLayer
            {
                name = "Upper", stateMachine = up, avatarMask = mask,
                blendingMode = AnimatorLayerBlendingMode.Override, defaultWeight = 1f,
            });
            AnimatorState S(string n, string clip, float x, float y, float speed = 1f)
            {
                var s = up.AddState(n, new Vector3(x, y));
                s.motion = C(clip);
                s.speed = speed;
                return s;
            }
            var relaxed = S("Relaxed", "Rifle_Idle", 0, 0);
            var toAim = S("DownToAim", "Rifle_Down_To_Aim", 250, -80, 1.6f);
            var aim = S("Aim", aimIdle, 500, 0);
            var toDown = S("AimToDown", "Rifle_Aim_To_Down", 250, 80, 1.2f);
            var fire = S("Fire", "Firing_Rifle", 750, 0);
            fire.speedParameterActive = true;       // 쿨타임이 클립(0.27초)보다 짧은 무기는 빨리 재생
            fire.speedParameter = "FireSpeed";
            var swap = S("Swap", "Grab_Rifle", 250, 220, 2.5f);     // 2.6초 → 약 1초
            var hit = S("Hit", "Hit_Reaction", 500, 220);
            var uDeath = S("Death", "Death", 750, 220);
            up.defaultState = relaxed;

            Go(relaxed, toAim, 0.1f).AddCondition(AnimatorConditionMode.If, 0, "Aiming");
            Exit(toAim, aim, 0.85f, 0.15f);
            // 조준 → 내림: 숄더뷰가 아니고 사격 유지 시간도 끝났을 때 (발사 사이에는 조준 자세로 기다림)
            var aDown = Go(aim, toDown, 0.15f); aDown.AddCondition(AnimatorConditionMode.IfNot, 0, "Aiming"); aDown.AddCondition(AnimatorConditionMode.IfNot, 0, "Firing");
            Exit(toDown, relaxed, 0.85f, 0.15f);
            Go(toDown, toAim, 0.1f).AddCondition(AnimatorConditionMode.If, 0, "Aiming");
            // 한 발 반동이 끝나면 조준 대기 (Firing_Rifle 끝 = 조준 자세)
            Exit(fire, aim, 0.95f, 0.08f);
            var hitAim = Exit(hit, aim, 0.85f, 0.15f); hitAim.AddCondition(AnimatorConditionMode.If, 0, "Aiming");
            var hitRel = Exit(hit, relaxed, 0.85f, 0.15f); hitRel.AddCondition(AnimatorConditionMode.IfNot, 0, "Aiming");
            Exit(swap, relaxed, 0.92f, 0.12f);
            Go(uDeath, relaxed, 0.2f).AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");

            // Any State: 우선순위 = 사망 > 피격 > 교체 > 사격
            Any(up, uDeath, 0.1f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
            var aHit = Any(up, hit, 0.05f); aHit.AddCondition(AnimatorConditionMode.If, 0, "Hit"); aHit.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
            var aSwap = Any(up, swap, 0.08f); aSwap.AddCondition(AnimatorConditionMode.If, 0, "Swap"); aSwap.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
            var aFire = Any(up, fire, 0.04f); aFire.AddCondition(AnimatorConditionMode.If, 0, "Shot"); aFire.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
            aFire.canTransitionToSelf = true;       // 한 발마다 처음부터

            EditorUtility.SetDirty(ctrl);
            AssetDatabase.SaveAssets();
            var missing = new[] { aimIdle, "Rifle_Idle", "Walk_Forward", "Walk_Backward", "Walk_Left", "Walk_Right", "Jump_Up",
                "Death", "Rifle_Down_To_Aim", "Rifle_Aim_To_Down", "Firing_Rifle", "Grab_Rifle", "Hit_Reaction" }.Where(n => C(n) == null).ToArray();
            return $"[PenguinAnimator] 컨트롤러 생성: 클립 {clips.Count}개" + (slide != null ? " + 슬라이딩 3개" : " / 슬라이딩 클립 못 만듦(Rifle_Idle 없음)")
                   + (missing.Length > 0 ? " / 없음: " + string.Join(", ", missing) : "");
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

            var st = AnimationUtility.GetAnimationClipSettings(clip);
            st.loopTime = loop;
            st.loopBlend = false;
            AnimationUtility.SetAnimationClipSettings(clip, st);
            EditorUtility.SetDirty(clip);
            return clip;
        }

        static bool Configure(ModelImporter mi, string name, Avatar avatar)
        {
            bool changed = false;
            if (mi.animationType != ModelImporterAnimationType.Human) { mi.animationType = ModelImporterAnimationType.Human; changed = true; }
            if (mi.avatarSetup != ModelImporterAvatarSetup.CopyFromOther || mi.sourceAvatar != avatar)
            {
                mi.avatarSetup = ModelImporterAvatarSetup.CopyFromOther;
                mi.sourceAvatar = avatar;
                changed = true;
            }
            if (mi.materialImportMode != ModelImporterMaterialImportMode.None) { mi.materialImportMode = ModelImporterMaterialImportMode.None; changed = true; }
            if (!mi.importAnimation) { mi.importAnimation = true; changed = true; }

            bool loop = Loops.Contains(name);
            var cur = mi.clipAnimations;
            var defs = mi.defaultClipAnimations;
            string take = defs.Length > 0 ? defs[0].takeName : null;     // Mixamo = "mixamo.com", Blender = "Scene" 등
            bool ok = cur.Length == 1 && cur[0].name == name && cur[0].loopTime == loop && (take == null || cur[0].takeName == take)
                      && cur[0].lockRootRotation && cur[0].lockRootHeightY && cur[0].lockRootPositionXZ
                      && cur[0].keepOriginalOrientation && cur[0].keepOriginalPositionY && cur[0].keepOriginalPositionXZ;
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
