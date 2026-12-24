using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 캐릭터 모델 (2026-12-13): Resources/Characters/Penguin (Tripo 펭귄 V2 + Mixamo 리그, Humanoid).
    /// 뼈 자세는 코드로 만들지 않는다 — Animator(PenguinAnimator.controller, 에디터 PenguinAnimatorBuilder가 만듦)가 맡는다.
    /// 코드는 크기 맞춤(키 TargetHeight, 발 = 바닥), 조준 방향으로 몸 돌리기, Animator 파라미터 넣기만 한다.
    ///  - MoveX/MoveZ: 몸 기준 이동 방향(2D 블렌드), MoveSpeed: 걷기 재생 속도
    ///  - AimBlend: 서 있을 때 총 내림(0) ↔ 조준 자세(1). 숄더뷰(E)거나 쏘는 중이면 1.
    ///    쏘는 중 = 마지막 발사 뒤 (무기 쿨타임 × 1.3 + 0.2초) 동안 — 느린 무기를 누르고 있어도 사이에 자세가 풀리지 않게
    ///  - 반동(Fire)·피격(Hit)은 Recoil 더하기 레이어, 쏘는·맞는 프레임에 바로 재생한다 (v19: 트리거 전환 없음)
    ///  - 무기 교체: Upper 레이어(두 팔)의 총을 내린 자세(Stow_*)를 레이어 무게로 섞는다 (UpdateSwap)
    ///  - Dead, 트리거 Jump
    ///  - 무기 자세 (2026-12-23): WRifle·WPistol·WLauncher·WMG = Move 안 무기 묶음별 이동 블렌드의 무게(합 1, SetWeaponPose로 0.15초에 옮김).
    ///    반동은 묶음마다 Recoil 레이어의 Fire·Fire_Pistol·Fire_Launcher·Fire_MG
    ///  - Sliding (v17): 엎드리기 → 슬라이드 루프 → 일어나기 (Base 레이어, 태그 "Slide"). 그동안 Upper·Recoil 레이어 무게 0
    ///  - 던지기: Throw 레이어 (ThrowReady = 누르는 동안 젖힌 자세, Throw = 떼면 던짐). 상체만이라 걸으면서 던진다
    /// 모델을 못 읽으면 null → CharacterView가 예전 캡슐을 쓴다.
    /// </summary>
    public sealed class CharacterModel
    {
        const string PrefabPath = "Characters/Penguin/Penguin";
        const string MaterialPath = "Characters/Penguin/Penguin_Mat";
        const string ControllerPath = "Characters/Penguin/PenguinAnimator";
        /// <summary>
        /// 걷기 재생 속도 = 실제 이동 속도(m/s) × 이 값 (모든 걷기 클립은 1초 한 바퀴). 5 m/s에서 초당 2.4바퀴의 종종걸음.
        /// 아이템·무기로 이동 속도가 바뀌면 발도 그만큼 빨라지거나 느려진다
        /// </summary>
        const float WalkPlaybackPerMps = 0.48f;

        static readonly int PMoveX = Animator.StringToHash("MoveX"), PMoveZ = Animator.StringToHash("MoveZ"),
            PMoveSpeed = Animator.StringToHash("MoveSpeed"), PAimBlend = Animator.StringToHash("AimBlend"),
            PFireSpeed = Animator.StringToHash("FireSpeed"), PDead = Animator.StringToHash("Dead"), PJump = Animator.StringToHash("Jump"),
            PSliding = Animator.StringToHash("Sliding"), PDiveSpeed = Animator.StringToHash("DiveSpeed"), PGetUpSpeed = Animator.StringToHash("GetUpSpeed"), TagSlide = Animator.StringToHash("Slide"), TagJump = Animator.StringToHash("Jump"),
            SHit = Animator.StringToHash("Hit"), SEmpty = Animator.StringToHash("Empty"),
            SThrowReady = Animator.StringToHash("ThrowReady"), SThrow = Animator.StringToHash("Throw");
        /// <summary>무기 자세 묶음 (PenguinAnimatorBuilder.WeaponPoses와 같은 순서)</summary>
        public const int PoseRifle = 0, PosePistol = 1, PoseLauncher = 2, PoseMG = 3, WeaponPoseCount = 4;
        static readonly int[] PWeaponPose = { Animator.StringToHash("WRifle"), Animator.StringToHash("WPistol"), Animator.StringToHash("WLauncher"), Animator.StringToHash("WMG") };
        static readonly int[] SFireByPose = { Animator.StringToHash("Fire"), Animator.StringToHash("Fire_Pistol"), Animator.StringToHash("Fire_Launcher"), Animator.StringToHash("Fire_MG") };
        static readonly int[] SStowByPose = { Animator.StringToHash("Stow_Rifle"), Animator.StringToHash("Stow_Pistol"), Animator.StringToHash("Stow_Launcher"), Animator.StringToHash("Stow_MG") };
        // 무기 교체 (12-24): 내림 → 잠깐 → 올림 = 0.4초. 가장 낮을 때 총구는 StowPitch만큼 아래, 총 길이는 StowScale배
        public const float SwapOutSeconds = 0.15f, SwapHoldSeconds = 0.03f, SwapInSeconds = 0.22f;
        public const float StowPitch = 60f, StowScale = 0.3f;
        /// <summary>평소(조준·사격·걷기가 아닐 때) 총구를 앞 아래로 내리는 각도 (도, 묶음별). 빌더가 날개를 이 각도의 총에 맞춘다</summary>
        public static readonly float[] LowPitch = { 25f, 40f, 25f, 15f };
        /// <summary>오른손에서 총 가운데까지 = 총 길이 × 이 값 (0.42 = 총 뒤끝 가까이를 잡음 → 총이 배를 뚫지 않는다)</summary>
        public const float GunHold = 0.42f;
        /// <summary>무기를 바꿀 때 자세가 넘어가는 시간 (초)</summary>
        const float WeaponPoseBlendSeconds = 0.15f;

        /// <summary>레이어 번호 (PenguinAnimatorBuilder가 만드는 순서)</summary>
        const int LayerUpper = 1, LayerRecoil = 2, LayerThrow = 3;
        /// <summary>화면 키 (m). 판정 몸통은 캡슐 높이 2 기준</summary>
        public const float TargetHeight = 1.9f;
        /// <summary>모델 Y축 보정(도). 클립 정면 = 조준 방향이라 0 (v19). 예전 350은 클립이 다른 뼈대로 잘못 읽혀 틀어진 만큼을 손으로 맞춘 값이었다</summary>
        public const float YawOffset = 0f;

        static GameObject s_prefab;
        static Material s_mat;
        static RuntimeAnimatorController s_ctrl;
        static bool s_triedLoad;
        static bool s_measured;
        static float s_scale = 1f, s_footY;
        static Quaternion s_faceFix = Quaternion.identity;

        public static void ResetStatics() { s_triedLoad = false; s_measured = false; s_prefab = null; s_mat = null; s_ctrl = null; }

        public Transform Root { get; private set; }
        public Renderer Body { get; private set; }
        /// <summary>총을 붙이는 손 뼈 (CharacterView가 매 프레임 총을 여기에 둔다)</summary>
        public Transform RightHand { get; private set; }
        public Transform LeftHand { get; private set; }

        Animator _anim;
        Transform _lUpLeg, _rUpLeg;
        Vector3 _rootPos;
        float _yaw;
        Vector3 _lastWorld;
        bool _hasLast;
        float _fireUntil = -100f;
        float _aimW, _gunW;
        bool _dead;
        bool _sliding;
        /// <summary>Upper·Recoil 레이어 무게: 사망이거나 슬라이딩 상태(태그 Slide) 동안 0 → 팔·머리까지 슬라이딩 클립이 맡는다</summary>
        float _upperW = 1f;
        float _slideShown;
        int _pose;
        readonly float[] _poseW = { 1f, 0f, 0f, 0f };

        public static CharacterModel Create(Transform pivot)
        {
            if (!s_triedLoad)
            {
                s_triedLoad = true;
                s_prefab = Resources.Load<GameObject>(PrefabPath);
                s_mat = Resources.Load<Material>(MaterialPath);
                s_ctrl = Resources.Load<RuntimeAnimatorController>(ControllerPath);
                if (s_ctrl == null) Debug.LogWarning($"[CharacterModel] Resources/{ControllerPath} 없음 → 애니메이션 없이 표시 (메뉴 Blockov/Character/Build Penguin Animator)");
                if (s_prefab == null) Debug.LogWarning($"[CharacterModel] Resources/{PrefabPath} 없음 → 캡슐로 표시");
            }
            if (s_prefab == null) return null;

            var go = Object.Instantiate(s_prefab);
            go.name = "Model";
            var m = new CharacterModel { Root = go.transform };
            if (!m.Setup())
            {
                Object.Destroy(go);
                s_prefab = null;    // 이번 플레이 동안은 캡슐
                return null;
            }
            m.Root.SetParent(pivot, false);
            m.Root.localScale = Vector3.one * s_scale;
            m._rootPos = new Vector3(0, -1f - s_footY * s_scale, 0);   // 피벗 = 발 + 1
            m.Root.localPosition = m._rootPos;
            return m;
        }

        Transform Bone(string n)
        {
            foreach (var t in Root.GetComponentsInChildren<Transform>(true))
                if (t.name == n || t.name.EndsWith(":" + n)) return t;
            return null;
        }

        bool Setup()
        {
            var smr = Root.GetComponentInChildren<SkinnedMeshRenderer>();
            if (smr == null) { Debug.LogWarning("[CharacterModel] SkinnedMeshRenderer 없음"); return false; }
            Body = smr;
            smr.sharedMaterial = s_mat != null ? s_mat : RuntimeMaterials.Lit;
            _anim = Root.GetComponentInChildren<Animator>();
            if (_anim != null)
            {
                _anim.applyRootMotion = false;      // 위치는 서버·이동 코드가 정한다 (클립은 모두 제자리)
                _anim.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
                _anim.runtimeAnimatorController = s_ctrl;
                _anim.enabled = s_ctrl != null;
            }

            _lUpLeg = Bone("LeftUpLeg"); _rUpLeg = Bone("RightUpLeg");
            RightHand = Bone("RightHand"); LeftHand = Bone("LeftHand");
            if (_lUpLeg == null || _rUpLeg == null)
            {
                Debug.LogWarning("[CharacterModel] mixamorig 다리 뼈를 찾지 못함 → 캡슐로 표시");
                return false;
            }
            if (!s_measured) Measure(smr);
            return true;
        }

        // 원점·회전 없음·배율 1 상태에서 한 번 잰다: 키·발 높이·정면
        void Measure(SkinnedMeshRenderer smr)
        {
            Root.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            Root.localScale = Vector3.one;
            var baked = new Mesh();
            smr.BakeMesh(baked, true);
            var tr = smr.transform;
            float minY = float.MaxValue, maxY = float.MinValue;
            foreach (var v in baked.vertices)
            {
                float y = (tr.position + tr.rotation * v).y;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
            Object.Destroy(baked);
            float h = maxY - minY;
            if (h < 1e-4f) { h = 1f; minY = 0f; }
            s_scale = TargetHeight / h;
            s_footY = minY;

            var right = _rUpLeg.position - _lUpLeg.position;
            right.y = 0;
            var fwd = right.sqrMagnitude > 1e-8f ? Vector3.Cross(right.normalized, Vector3.up) : Vector3.forward;
            var lFoot = Bone("LeftFoot"); var lToe = Bone("LeftToeBase");
            if (lFoot != null && lToe != null)
            {
                var toe = lToe.position - lFoot.position; toe.y = 0;
                if (Vector3.Dot(toe, fwd) < 0) fwd = -fwd;
            }
            s_faceFix = Quaternion.Inverse(Quaternion.LookRotation(fwd, Vector3.up));
            s_measured = true;
        }

        bool Animated => _anim != null && _anim.enabled && _anim.runtimeAnimatorController != null;

        /// <summary>
        /// 매 프레임 (CharacterView.LateUpdate): 몸을 조준 방향(피벗 공간 수평)으로 돌리고 이동·조준 파라미터를 넣는다.
        /// upright = 서서 다니는 중 (빈사·사망이면 false → 이동 블렌드 0), aiming = 조준 자세 (숄더뷰)
        /// </summary>
        public void Face(Vector3 aimDir, bool upright, bool aiming, float turnDegPerSec = 1080f)
        {
            if (Root == null) return;
            float dt = Time.deltaTime;
            if (aimDir.sqrMagnitude > 1e-6f)
            {
                float want = Mathf.Atan2(aimDir.x, aimDir.z) * Mathf.Rad2Deg;
                _yaw = Mathf.MoveTowardsAngle(_yaw, want, dt * turnDegPerSec);
            }
            Root.localRotation = Quaternion.Euler(0, _yaw + YawOffset, 0) * s_faceFix;
            Root.localPosition = _rootPos;
            bool firing = Time.time < _fireUntil;
            // 서 있을 때 온몸 조준 자세: 숄더뷰거나 쏘는 중
            _aimW = Mathf.MoveTowards(_aimW, (aiming || firing) && upright ? 1f : 0f, dt / (firing && !aiming ? 0.12f : 0.3f));

            // 이동 (수평 속도 → 몸 기준 방향)
            var ch = Root.parent != null && Root.parent.parent != null ? Root.parent.parent : Root.parent;
            var world = ch != null ? ch.position : Root.position;
            var vel = _hasLast && dt > 0 ? (world - _lastWorld) / dt : Vector3.zero;
            _lastWorld = world; _hasLast = true;
            vel.y = 0;
            float speed = vel.magnitude;
            if (speed > 40f || !upright) { speed = 0f; vel = Vector3.zero; }     // 순간이동·빈사·사망
            // 조준·걷기·점프 클립은 총을 정면으로 겨눈 자세 → 그동안 총구는 조준 방향. 자세(AimBlend)와 같은 빠르기로 옮겨 날개가 총에서 떨어지지 않게
            bool jumping = Animated && (_anim.GetCurrentAnimatorStateInfo(0).tagHash == TagJump
                           || (_anim.IsInTransition(0) && _anim.GetNextAnimatorStateInfo(0).tagHash == TagJump));
            _gunW = Mathf.MoveTowards(_gunW, aiming || firing || jumping || speed > 0.5f ? 1f : 0f, dt / (firing || jumping || speed > 0.5f ? 0.12f : 0.3f));
            if (!Animated) return;
            var local = Quaternion.Euler(0, -_yaw, 0) * vel;
            Vector2 mv = speed > 0.5f ? new Vector2(local.x, local.z) / speed * Mathf.Clamp01(speed / 2f) : Vector2.zero;
            _anim.SetFloat(PMoveX, mv.x, 0.1f, dt);
            _anim.SetFloat(PMoveZ, mv.y, 0.1f, dt);
            _anim.SetFloat(PMoveSpeed, speed > 0.5f ? Mathf.Clamp(speed * WalkPlaybackPerMps, 0.4f, 5f) : 1f);

            // 무기 자세: 지금 묶음 쪽으로 무게를 옮기고 합을 1로
            float sum = 0f;
            for (int i = 0; i < WeaponPoseCount; i++) { _poseW[i] = Mathf.MoveTowards(_poseW[i], i == _pose ? 1f : 0f, dt / WeaponPoseBlendSeconds); sum += _poseW[i]; }
            for (int i = 0; i < WeaponPoseCount; i++) _anim.SetFloat(PWeaponPose[i], sum > 1e-4f ? _poseW[i] / sum : (i == _pose ? 1f : 0f));

            _anim.SetFloat(PAimBlend, _aimW);      // 정지 자세: Rifle_Idle ↔ 조준 대기 (숄더뷰 전환 0.3초, 사격 0.12초)
            _anim.SetBool(PDead, _dead);

            // v17 슬라이딩. 슬라이딩 중 점프는 엎드린 채 뛴다 → 트리거를 남겨 두면 일어난 뒤 헛점프가 나온다
            _anim.SetBool(PSliding, _sliding && !_dead);
            if (_sliding) _anim.ResetTrigger(PJump);
            bool inSlide = _anim.GetCurrentAnimatorStateInfo(0).tagHash == TagSlide
                           || (_anim.IsInTransition(0) && _anim.GetNextAnimatorStateInfo(0).tagHash == TagSlide);
            _slideShown = Mathf.MoveTowards(_slideShown, inSlide ? 1f : 0f, dt / 0.1f);
            _upperW = _dead ? 0f : 1f - _slideShown;
            for (int i = LayerRecoil; i < _anim.layerCount; i++) _anim.SetLayerWeight(i, _upperW);
            UpdateSwap(dt);
        }

        /// <summary>들고 있는 무기의 자세 묶음 (PoseRifle·PosePistol·PoseLauncher·PoseMG). 처음 한 번은 바로 그 자세로</summary>
        public void SetWeaponPose(int pose, bool instant = false)
        {
            pose = Mathf.Clamp(pose, 0, WeaponPoseCount - 1);
            if (instant) for (int i = 0; i < WeaponPoseCount; i++) _poseW[i] = i == pose ? 1f : 0f;
            _pose = pose;
        }
        public int WeaponPose => _pose;

        /// <summary>v17 슬라이딩 자세를 원함 (CharacterView: 슬라이딩 중이고 구르는 중이 아님)</summary>
        public void SetSliding(bool on) => _sliding = on;
        /// <summary>엎드리기·일어나기 클립 길이 (초, PenguinAnimatorBuilder의 dive·getUp 마지막 키)</summary>
        const float DiveClipSeconds = 0.32f, GetUpClipSeconds = 0.36f;
        /// <summary>엎드리기·일어나기에 걸릴 시간(초). 0 = 클립 길이 그대로 (슬라이딩). 구르기는 단계 시간에 맞춘다</summary>
        public void SetSlideTiming(float diveSeconds, float getUpSeconds)
        {
            if (!Animated) return;
            _anim.SetFloat(PDiveSpeed, diveSeconds > 0.01f ? DiveClipSeconds / diveSeconds : 1f);
            _anim.SetFloat(PGetUpSpeed, getUpSeconds > 0.01f ? GetUpClipSeconds / getUpSeconds : 1f);
        }
        /// <summary>슬라이딩 자세 비율 (0 = 서 있음, 1 = 슬라이딩 애니메이션이 온몸을 맡음). 총을 몸 옆에 눕힐 때 쓴다</summary>
        public float SlideWeight => Animated ? _slideShown : 0f;

        /// <summary>Firing_Rifle 한 번(한 발 반동) 길이</summary>
        const float ShotClipSeconds = 0.267f;

        /// <summary>
        /// 쐈다 (총구 화염과 같은 때): 반동을 이번 프레임에 처음부터 재생, holdSeconds 동안 조준 자세 유지.
        /// interval = 무기 쿨타임(초). 클립보다 짧으면 그만큼 빨리 재생해 반동 한 번 = 한 발
        /// </summary>
        public void Fire(float holdSeconds, float interval)
        {
            _fireUntil = Mathf.Max(_fireUntil, Time.time + holdSeconds);
            if (!Animated || _dead) return;
            _anim.SetFloat(PFireSpeed, interval > 0.01f ? Mathf.Max(1f, ShotClipSeconds / interval) : 1f);
            int fire = SFireByPose[_pose];
            if (_anim.layerCount > LayerRecoil && !_anim.HasState(LayerRecoil, fire)) fire = SFireByPose[PoseRifle];   // 예전 컨트롤러
            PlayOn(LayerRecoil, fire);
        }

        /// <summary>총구를 조준 방향(정면)으로 둘 비율: 숄더뷰·쏘는 중·걷는 중이면 1, 아니면 0 (부드럽게)</summary>
        public float GunForwardWeight => _gunW;
        public void Hit() { if (Animated && !_dead) PlayOn(LayerRecoil, SHit); }
        // ── 무기 교체: Upper 레이어(두 팔)의 "내린 자세"를 무게로 섞는다. 언제 총 모양을 바꿀지는 CharacterView가 정한다 ──
        /// <summary>내린 정도 0~1 (직선). 화면에는 부드럽게(SmoothStep) 쓴다</summary>
        float _swapRaw, _swapHold;
        bool _swapLowering;
        int _stowPose = -1;
        /// <summary>내린 정도 (0 = 평소, 1 = 가장 낮음). 총 방향·길이도 이 값을 따른다</summary>
        public float SwapWeight { get; private set; }
        public bool SwapAtMiddle => _swapLowering && _swapRaw >= 1f;
        public void SwapLower() => _swapLowering = true;
        public void SwapRaise() { if (_swapLowering && _swapRaw >= 1f) _swapHold = SwapHoldSeconds; _swapLowering = false; }
        public void SwapFromMiddle() { _swapRaw = 1f; _swapHold = 0f; _swapLowering = false; }
        public void EndSwap() { _swapLowering = false; _swapHold = 0f; _swapRaw = Mathf.Min(_swapRaw, 0.3f); }
        void UpdateSwap(float dt)
        {
            if (_swapLowering) _swapRaw = Mathf.Min(1f, _swapRaw + dt / SwapOutSeconds);
            else if (_swapHold > 0f) _swapHold -= dt;
            else _swapRaw = Mathf.Max(0f, _swapRaw - dt / SwapInSeconds);
            SwapWeight = Mathf.SmoothStep(0f, 1f, _swapRaw) * _upperW;
            if (_anim.layerCount <= LayerUpper) return;
            if (_swapRaw > 0f && _stowPose != _pose) { _stowPose = _pose; PlayOn(LayerUpper, SStowByPose[_pose]); }
            _anim.SetLayerWeight(LayerUpper, SwapWeight);
        }
        /// <summary>더하기 레이어라 첫 프레임 = 변화 0 → 전환 없이 바로 재생해도 튀지 않는다</summary>
        void PlayOn(int layer, int state) { if (_anim.layerCount > layer) _anim.Play(state, layer, 0f); }
        /// <summary>던지기 (Throw 레이어, 상체만): 손을 놓는 때·동작 길이 (초). 빌더(BuildThrowClips)가 이 시각에 맞춰 굽는다</summary>
        public const float ThrowReleaseSeconds = 0.08f, ThrowSeconds = 0.5f;
        bool _throwReady;
        float _throwAt = -10f;
        public bool Throwing => Time.time - _throwAt < ThrowSeconds;
        /// <summary>던진 물건이 손을 떠나고 동작이 끝나기 전</summary>
        public bool HandEmpty => Throwing && Time.time - _throwAt >= ThrowReleaseSeconds;
        /// <summary>팔을 뒤로 젖히고 기다리기 시작/그만두기</summary>
        public void SetThrowReady(bool on)
        {
            if (_throwReady == on) return;
            _throwReady = on;
            if (Animated && !_dead && _anim.layerCount > LayerThrow) _anim.CrossFadeInFixedTime(on ? SThrowReady : SEmpty, on ? 0.1f : 0.15f, LayerThrow, 0f);
        }
        public void Throw()
        {
            _throwReady = false;
            if (_dead) return;
            _throwAt = Time.time;
            if (Animated && _anim.layerCount > LayerThrow) _anim.CrossFadeInFixedTime(SThrow, 0.04f, LayerThrow, 0f);
        }
        public void Jump() { if (Animated && !_dead && !_sliding) _anim.SetTrigger(PJump); }
        public void SetDead(bool dead)
        {
            _dead = dead;
            if (!Animated) return;
            _anim.SetBool(PDead, dead);
            if (!dead) { _sliding = false; _anim.SetBool(PSliding, false); _anim.ResetTrigger(PJump); _swapRaw = 0f; _swapLowering = false; PlayOn(LayerRecoil, SEmpty); PlayOn(LayerThrow, SEmpty); _throwReady = false; }
        }
        public bool HasAnimation => Animated;
    }
}
