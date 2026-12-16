using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 캐릭터 모델 (2026-12-13): Resources/Characters/Penguin (Tripo 펭귄 V2 + Mixamo 리그, Humanoid).
    /// 뼈 자세는 코드로 만들지 않는다 — Animator(PenguinAnimator.controller, 에디터 PenguinAnimatorBuilder가 만듦)가 맡는다.
    /// 코드는 크기 맞춤(키 TargetHeight, 발 = 바닥), 조준 방향으로 몸 돌리기, Animator 파라미터 넣기만 한다.
    ///  - MoveX/MoveZ: 몸 기준 이동 방향(2D 블렌드), MoveSpeed: 걷기 재생 속도
    ///  - Aiming: 숄더뷰(E)면 조준 자세, 쿼터뷰면 총 내림 (CharacterView가 정함)
    ///  - Firing: 마지막 발사 뒤 (무기 쿨타임 × 1.3 + 0.2초) 동안 — 느린 무기를 누르고 있어도 사이에 자세가 풀리지 않게
    ///  - Dead, 트리거 Jump·Hit·Swap
    ///  - Sliding (v17, 2026-12-17): 엎드리기 → 슬라이드 루프 → 일어나기 (Base 레이어, 태그 "Slide"). 그동안 Upper 레이어 무게 0
    /// 모델을 못 읽으면 null → CharacterView가 예전 캡슐을 쓴다.
    /// </summary>
    public sealed class CharacterModel
    {
        const string PrefabPath = "Characters/Penguin/Penguin";
        const string MaterialPath = "Characters/Penguin/Penguin_Mat";
        const string ControllerPath = "Characters/Penguin/PenguinAnimator";
        /// <summary>걷기 클립 재생 속도: 이동 속도(m/s) × 이 값 (클립 1초 한 주기)</summary>
        const float WalkPlaybackPerMps = 0.2f;

        static readonly int PMoveX = Animator.StringToHash("MoveX"), PMoveZ = Animator.StringToHash("MoveZ"),
            PMoveSpeed = Animator.StringToHash("MoveSpeed"), PAiming = Animator.StringToHash("Aiming"),
            PFiring = Animator.StringToHash("Firing"), PDead = Animator.StringToHash("Dead"),
            PAimBlend = Animator.StringToHash("AimBlend"), PShot = Animator.StringToHash("Shot"), PFireSpeed = Animator.StringToHash("FireSpeed"), PJump = Animator.StringToHash("Jump"), PHit = Animator.StringToHash("Hit"), PSwap = Animator.StringToHash("Swap"),
            PSliding = Animator.StringToHash("Sliding"), TagSlide = Animator.StringToHash("Slide");
        /// <summary>화면 키 (m). 판정 몸통은 캡슐 높이 2 기준</summary>
        public const float TargetHeight = 1.9f;
        /// <summary>모델 Y축 보정(도): 애니메이션(Humanoid) 정면과 조준 방향을 맞춘다 (2026-12-13 사용자 확인값: 260 → +90)</summary>
        public const float YawOffset = 350f;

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
        /// <summary>Upper(총 자세) 레이어 무게: 슬라이딩 상태(태그 Slide) 동안 0 → 팔·머리까지 슬라이딩 클립이 맡는다</summary>
        float _upperW = 1f;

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
        public void Face(Vector3 aimDir, bool upright, bool aiming)
        {
            if (Root == null) return;
            float dt = Time.deltaTime;
            if (aimDir.sqrMagnitude > 1e-6f)
            {
                float want = Mathf.Atan2(aimDir.x, aimDir.z) * Mathf.Rad2Deg;
                _yaw = Mathf.MoveTowardsAngle(_yaw, want, dt * 1080f);
            }
            Root.localRotation = Quaternion.Euler(0, _yaw + YawOffset, 0) * s_faceFix;
            Root.localPosition = _rootPos;
            bool firing = Time.time < _fireUntil;
            // 하체(골반·척추) 조준 자세: 숄더뷰거나 쏘는 중 (상체 레이어는 팔만 덮어쓰므로 몸통 자세는 여기서 정해진다)
            _aimW = Mathf.MoveTowards(_aimW, (aiming || firing) && upright ? 1f : 0f, dt / (firing && !aiming ? 0.12f : 0.3f));
            _gunW = Mathf.MoveTowards(_gunW, aiming || firing ? 1f : 0f, dt / 0.12f);
            if (!Animated) return;

            // 이동 (수평 속도 → 몸 기준 방향)
            var ch = Root.parent != null && Root.parent.parent != null ? Root.parent.parent : Root.parent;
            var world = ch != null ? ch.position : Root.position;
            var vel = _hasLast && dt > 0 ? (world - _lastWorld) / dt : Vector3.zero;
            _lastWorld = world; _hasLast = true;
            vel.y = 0;
            float speed = vel.magnitude;
            if (speed > 40f || !upright) { speed = 0f; vel = Vector3.zero; }     // 순간이동·빈사·사망
            var local = Quaternion.Euler(0, -_yaw, 0) * vel;
            Vector2 mv = speed > 0.5f ? new Vector2(local.x, local.z) / speed * Mathf.Clamp01(speed / 2f) : Vector2.zero;
            _anim.SetFloat(PMoveX, mv.x, 0.1f, dt);
            _anim.SetFloat(PMoveZ, mv.y, 0.1f, dt);
            _anim.SetFloat(PMoveSpeed, speed > 0.5f ? Mathf.Clamp(speed * WalkPlaybackPerMps, 0.8f, 2.2f) : 1f);

            _anim.SetBool(PAiming, aiming);
            _anim.SetFloat(PAimBlend, _aimW);      // 하체 정지 자세: Rifle_Idle ↔ 조준 대기 (숄더뷰 전환 0.3초, 사격 0.12초)
            _anim.SetBool(PFiring, firing);
            _anim.SetBool(PDead, _dead);

            // v17 슬라이딩
            _anim.SetBool(PSliding, _sliding && !_dead);
            if (_anim.layerCount > 1)
            {
                bool inSlide = _anim.GetCurrentAnimatorStateInfo(0).tagHash == TagSlide
                               || (_anim.IsInTransition(0) && _anim.GetNextAnimatorStateInfo(0).tagHash == TagSlide);
                _upperW = Mathf.MoveTowards(_upperW, inSlide ? 0f : 1f, dt / 0.1f);
                _anim.SetLayerWeight(1, _upperW);
            }
        }

        /// <summary>v17 슬라이딩 자세를 원함 (CharacterView: 슬라이딩 중이고 구르는 중이 아님)</summary>
        public void SetSliding(bool on) => _sliding = on;
        /// <summary>슬라이딩 자세 비율 (0 = 서 있음, 1 = 슬라이딩 애니메이션이 온몸을 맡음). 총을 몸 옆에 눕힐 때 쓴다</summary>
        public float SlideWeight => Animated ? 1f - _upperW : 0f;

        /// <summary>Firing_Rifle 한 번(한 발 반동) 길이</summary>
        const float ShotClipSeconds = 0.267f;

        /// <summary>
        /// 쐈다 (총구 화염과 같은 때): 반동 한 번 재생(Shot), holdSeconds 동안 조준 자세 유지.
        /// interval = 무기 쿨타임(초). 클립보다 짧으면 그만큼 빨리 재생해 반동 한 번 = 한 발
        /// </summary>
        public void Fire(float holdSeconds, float interval)
        {
            _fireUntil = Mathf.Max(_fireUntil, Time.time + holdSeconds);
            if (!Animated || _dead) return;
            _anim.SetFloat(PFireSpeed, interval > 0.01f ? Mathf.Max(1f, ShotClipSeconds / interval) : 1f);
            _anim.SetTrigger(PShot);
        }

        /// <summary>총구를 조준 방향(정면)으로 둘 비율: 숄더뷰거나 쏘는 중이면 1, 아니면 0 (부드럽게)</summary>
        public float GunForwardWeight => _gunW;
        public void Hit() { if (Animated && !_dead) _anim.SetTrigger(PHit); }
        public void Swap() { if (Animated && !_dead) _anim.SetTrigger(PSwap); }
        public void Jump() { if (Animated && !_dead) _anim.SetTrigger(PJump); }
        public void SetDead(bool dead)
        {
            _dead = dead;
            if (!Animated) return;
            _anim.SetBool(PDead, dead);
            if (!dead) { _sliding = false; _anim.SetBool(PSliding, false); _anim.ResetTrigger(PShot); _anim.ResetTrigger(PHit); _anim.ResetTrigger(PSwap); _anim.ResetTrigger(PJump); }
        }
        public bool HasAnimation => Animated;
    }
}
