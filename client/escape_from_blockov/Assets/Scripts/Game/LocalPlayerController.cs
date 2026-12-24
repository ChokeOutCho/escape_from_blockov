using Blockov.Net;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Blockov.Game
{
    /// <summary>
    /// 로컬 플레이어 조작 (game-spec 4, 12.2, 6): 클라 권위 이동(예측) + 서버 검증.
    ///  - WASD 8방향(정규화), Shift 누르는 동안 달리기(속도 x SprintMultiplier), 마우스 조준(지면 y=0), 좌클릭 사격(누르고 있으면 연사)
    ///  - 1/2 무기 전환(1 특수 무기, 2 권총), 3 투척·4 붕대, 구르기 = 같은 방향키(WASD) 두 번(8m, 0.6초, v19), Shift = 슬라이딩만
    ///  - v13 (game-spec 24장): Space 점프(최고 1.5m, 체공 0.63초) → 1.2m 이하 낮은 구조물 위에 올라서기. 높이는 ObstacleMap.StepMove와 같은 공식
    ///    (서버도 같은 공식으로 y를 계산해 검증). E 숄더뷰 ↔ 쿼터뷰 (CameraRig), 숄더뷰는 카메라 기준 이동·화면 가운데 조준·우클릭 정조준
    ///  - v9 스태미나 (19.8): 달리기 초당 20, 구르기 30, 0.8초 쉬면 초당 25 회복, 0이 되면 20까지 달리기 불가. 서버와 같은 규칙
    ///  - v9 빈사 (19.15): 2m/s로 기어가기만 (사격·구르기·붕대·무기 전환·상자 없음)
    ///  - v9 모바일 (19.10): TouchControls가 켜져 있으면 왼쪽 스틱 이동, 오른쪽 스틱 조준·사격
    ///  - 조준선: 캐릭터 → 마우스 지면 (사거리 밖 구간은 어둡게)
    ///  - CS_MOVE: 이동 중이거나 조준 5° 이상 변화 → 100ms마다, 속도 변화 → 즉시(최소 50ms 간격). 구르는 동안은 보내지 않음
    ///  - CS_FIRE: 흔들림(±JitterDeg) 적용 후 방향 + ViewTimeMs + SpreadSeed, 로컬 탄 생성
    /// </summary>
    [RequireComponent(typeof(CharacterView))]
    public sealed class LocalPlayerController : MonoBehaviour
    {
        const float MoveSendInterval = 0.1f;
        const float MinSendInterval = 0.05f;
        const float AimSendThreshold = 5f;

        public CameraRig Rig;

        CharacterView _view;
        Vector2 _pos;
        Vector2 _vel;
        float _aim;

        ushort _moveSeq;
        uint _shotSeq;
        float _lastSendTime = -10f;
        Vector2 _lastSentVel;
        float _lastSentAim;
        float _nextFireTime;        // 무기 전환 직후 잠깐 (0.15초) 못 쏜다
        bool _forceSend;
        // 2026-12-12 무기별 쿨타임 (탄창·재장전 대신, weapons.txt intervalMs): 슬롯(0 특수 / 1 기본)마다 따로 돈다 → 1↔2 교체로 건너뛸 수 없음 (서버 SlotCooldownOk)
        readonly float[] _cdStart = new float[3], _cdEnd = new float[3];     // v17: 2 = 두 번째 주무기
        /// <summary>슬롯(0 특수 / 1 기본) 쿨타임 남은 비율 1 → 0</summary>
        public float CooldownLeft01(int si) => si < 0 || si > 2 || _cdEnd[si] <= Time.time ? 0f : Mathf.Clamp01((_cdEnd[si] - Time.time) / Mathf.Max(0.01f, _cdEnd[si] - _cdStart[si]));
        /// <summary>슬롯 쿨타임 남은 시간 (초)</summary>
        public float CooldownLeft(int si) => si < 0 || si > 2 ? 0f : Mathf.Max(0f, _cdEnd[si] - Time.time);
        bool SlotReady => Time.time >= _cdEnd[GameSession.AmmoSlot];
        void StartCooldown(WeaponDef w)
        {
            int si = GameSession.AmmoSlot;
            // v17: 연사 중이면 지난 쿨타임 끝에서 이어 센다 (프레임 단위로 올림되면 짧은 쿨타임일수록 느려져 기관총 = 소총의 절반이 어긋난다)
            float from = Time.time - _cdEnd[si] < Mathf.Min(Time.deltaTime, 0.05f) ? _cdEnd[si] : Time.time;
            _cdStart[si] = from;
            _cdEnd[si] = from + w.FireIntervalMs / 1000f;
        }
        /// <summary>기관총(예열 무기)은 쏘는 동안(왼쪽 버튼을 누르는 동안) 이동·구르기 불가 (2026-12-12)</summary>
        public bool StationaryFiring { get; private set; }

        // 구르기
        float _rollStart = -10f;
        float _rollSeconds = GameSession.RollSeconds;       // 이번 구르기 시간 (시작할 때 정함)
        // v19: 같은 방향키 두 번 누르기 (W A S D 순서). 다른 방향키를 누르면 처음부터 다시 센다
        int _tapKey = -1;
        float _tapTime = -10f;
        bool DoubleTap(int key, bool pressed)
        {
            if (!pressed) return false;
            bool twice = _tapKey == key && Time.unscaledTime - _tapTime <= GameSession.DoubleTapSeconds;
            _tapKey = twice ? -1 : key;      // 세 번 빠르게 눌러도 구르기는 한 번
            _tapTime = Time.unscaledTime;
            return twice;
        }
        // v13 높이·점프 (game-spec 24장)
        ObstacleMap.VState _vs;
        // v13 곡사·투척·넉백 (game-spec 25장)
        float _lobHoldStart = -1f;      // 유탄발사기 왼쪽 버튼을 누른 시각 (-1 = 안 누름)
        bool _grenadeMode;              // 3: 수류탄을 든 상태 (좌클릭 짧게 = 커서 지점, 길게 = 유탄처럼 거리가 오가다 떼면 투척)
        float _grenadeHoldStart = -1f;
        float _aimTargetY = 1.3f, _aimTargetDist;       // 탄 연출: 조준 지점 높이·수평 거리
        float _lastThrowTime = -10f;
        bool _fireHeldPrev;
        LobPreview _preview;
        float _kbStart = -10f, _kbDur;
        Vector2 _kbFrom, _kbTo;
        float _lastJumpTime = -10f;
        float _landTime = -10f;
        // 스태미나
        float _stamina = GameSession.StaminaMax;
        bool _exhausted;
        float _staminaUsedAt = -10f;
        Vector2 _rollFrom, _rollTo;

        // v17 슬라이딩 (game-spec 30장): Shift를 누르고 있으면 배로 미끄러진다. 자동차처럼 W 가속 · S 브레이크 · A/D 방향 전환
        bool _sliding;              // Shift를 누르고 미끄러지는 중
        bool _slideTail;            // Shift를 뗀 뒤 걷기 속도까지 줄어드는 중
        float _slideSpeed;          // 진행 속도 (m/s)
        float _slideHeading;        // 진행 방향 (도, Unity Y 회전: 앞 = (sin, cos))
        Vector2 _slideLaunchInput;  // 옆·뒤로 출발했을 때 처음 누른 키: 바꿀 때까지는 '앞으로 가속'으로 본다 (S+Shift가 바로 브레이크가 되지 않게)
        /// <summary>속도감 연출 세기 (0 = 14 m/s 이하, 1 = 16 m/s 이상)</summary>
        public float SlideSpeed01 => SlideBlocksFire ? Mathf.InverseLerp(GameSession.SlideFxFrom, GameSession.SlideFxFull, _slideSpeed) : 0f;
        /// <summary>미끄러지는 중 (Shift를 누르고 있음)</summary>
        public bool IsSliding => _sliding;
        /// <summary>슬라이딩 중이거나 아직 걷기 속도보다 빠르다 → 사격·투척 불가 (서버도 걷기 × 1.3 초과 이동 중의 사격을 버린다)</summary>
        public bool SlideBlocksFire => _sliding || _slideTail;

        // 붕대
        float _bandageStart = -10f;
        Vector2 _lastMoveDir;
        bool _usingBandage;

        // 조준선
        Transform _aimNear, _aimFar;
        MaterialPropertyBlock _mpb;

        public Vector2 Position => _pos;
        public bool IsSprinting { get; private set; }
        public bool InputEnabled { get; set; } = true;
        /// <summary>이번 프레임에 이동 입력(WASD)이 있는가 → F 상호작용 취소</summary>
        public bool HasMoveInput { get; private set; }
        public bool IsRolling => Time.time - _rollStart < _rollSeconds;
        /// <summary>v9 스태미나 0~100 / 바닥나서 회복 대기 중</summary>
        public float Stamina => _stamina;
        public bool Exhausted => _exhausted;
        public bool CanRoll => GameSession.CanRollGear && _stamina >= GameSession.StaminaRoll && !IsDowned && !_vs.Air && !IsKnockedBack;
        /// <summary>v13 폭발에 밀려나는 중 (25.4)</summary>
        public bool IsKnockedBack => Time.time - _kbStart < _kbDur;
        /// <summary>v13 수류탄을 든 상태 (5)</summary>
        public bool GrenadeMode => _grenadeMode;
        /// <summary>v13: 발 높이 / 공중인가 / 점프할 수 있나</summary>
        public float FootY => _vs.Y;
        public bool IsAirborne => _vs.Air;
        public bool CanJump => !_vs.Air && !IsDowned && !IsRolling && !IsKnockedBack && Time.time - _lastJumpTime >= GameSession.JumpCooldown;
        /// <summary>v9 빈사 중 (GameController가 SC_PLAYER_DOWN·SC_REVIVE로 바꾼다)</summary>
        public bool IsDowned { get; set; }
        /// <summary>v14 생존전 낙하 중 (game-spec 26.2): 수평 이동만 (낙하 속도, 벽 판정 없음). 사격·점프·구르기·무기 없음</summary>
        public bool Falling { get; set; }
        bool _fireBlockUntilRelease;
        /// <summary>붕대 사용 진행률 (사용 중이 아니면 -1)</summary>
        public float BandageProgress => _usingBandage ? Mathf.Clamp01((Time.time - _bandageStart) / Mathf.Max(0.1f, UseSeconds)) : -1f;
        /// <summary>v17 지금 먹는 것의 사용 시간(초)·아이템 (33.6)</summary>
        public float UseSeconds { get; private set; } = GameSession.BandageSeconds;
        public byte UsingItem { get; private set; }
        /// <summary>마지막 발사 시각 (Time.time) — 사격하면 깃발 점령 참여가 풀린다 (18.3)</summary>
        public float LastFireTime { get; private set; } = -10f;

        void Awake()
        {
            _view = GetComponent<CharacterView>();
            _preview = LobPreview.Create();
            _mpb = new MaterialPropertyBlock();
            _aimNear = MakeLine("AimLine", new Color(1f, 0.95f, 0.55f));
            _aimFar = MakeLine("AimLineOut", new Color(0.35f, 0.35f, 0.35f));
        }

        Transform MakeLine(string n, Color c)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = n;
            Destroy(go.GetComponent<Collider>());
            RuntimeMaterials.Apply(go);
            _mpb.SetColor("_BaseColor", c);
            _mpb.SetColor("_Color", c);
            go.GetComponent<Renderer>().SetPropertyBlock(_mpb);
            go.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            go.SetActive(false);
            return go.transform;
        }

        void OnDestroy()
        {
            if (_preview != null) Destroy(_preview.gameObject);
            if (_aimNear != null) Destroy(_aimNear.gameObject);
            if (_aimFar != null) Destroy(_aimFar.gameObject);
        }

        public void Teleport(float x, float z)
        {
            _pos = new Vector2(x, z);
            _rollStart = -10f;      // 보정은 구르기를 끊는다
            _slideSpeed = Mathf.Min(_slideSpeed, GameSession.MoveSpeed);     // v17: 보정되면 슬라이딩 속도도 걷기로
            _kbDur = 0f;            // v13: 넉백도
            // v13: 보정·부활 위치의 발밑 높이에 선다 (서버도 그 위치의 높이를 쓴다)
            _vs = new ObstacleMap.VState { Y = ObstacleMap.FootFloor(x, z, GameSession.CharacterRadius - 0.1f), Vy = 0f, Air = false };
            _view.SetPosition(x, z, _vs.Y);
            _forceSend = true;
        }

        /// <summary>서버 SC_INVENTORY 수신 후 (장착 무기가 바뀌었을 수 있음)</summary>
        public void OnInventory()
        {
            _view.WeaponId = GameSession.WeaponId;
        }

        /// <summary>부활(SC_RESPAWN): 스태미나 가득</summary>
        public void ResetStamina()
        {
            _stamina = GameSession.StaminaMax;
            _exhausted = false;
            _staminaUsedAt = -10f;
            IsDowned = false;
        }

        /// <summary>빈사 시작: 하던 일 취소</summary>
        public void OnDowned()
        {
            IsDowned = true;
            StopSpin();
            GameSession.Reloading = false;
            _usingBandage = false;
            _rollStart = -10f;
            IsSprinting = false;
            _forceSend = true;
        }

        /// <summary>서버 SC_HP(본인) 수신: 붕대 완료</summary>
        public void OnHealed()
        {
            // v10.1: 영역 회복(+2)도 SC_HP로 온다 → 붕대 시간이 거의 끝났을 때만 붕대 완료로 본다 (전에는 게이지가 중간에 끊겨도 서버는 계속 감았다)
            if (!_usingBandage || Time.time - _bandageStart < UseSeconds - 0.4f) return;
            SoundManager.Play(SoundManager.Heal);
            _usingBandage = false;
        }
        /// <summary>서버가 붕대를 취소하는 행동(진열대 무기 교체 등)을 클라에서 했을 때</summary>
        public void CancelBandagePublic() => _usingBandage = false;

        void CancelBandage() => _usingBandage = false;

        void Update()
        {
            if (_view.IsDying || !GameSession.InGame)
            {
                if (_sliding || _slideTail) { _sliding = _slideTail = false; _view.Sliding = false; }
                CameraRig.ForceShoulder = false;
                CameraRig.SlideSpeed01 = 0f;
                ShowAimLine(false, default, default, 0);
                return;
            }
            float dt = Mathf.Min(Time.deltaTime, 0.1f);

            // 입력
            Vector2 input = Vector2.zero;
            bool fireHeld = false, sprint = false, rollPressed = false, reloadPressed = false, jumpPressed = false, adsHeld = false;
            bool slideHeld = false;     // Shift를 누르고 있음 → 슬라이딩 (v19: 누르는 즉시, 구르기 없음)
            int slotPressed = 0;
            Vector2 mouseScreen = Vector2.zero;
            bool touch = TouchControls.Active;
            bool shoulder = CameraRig.Shoulder && Rig != null && !touch;      // v13 숄더뷰 (24.1)
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            var mouse = touch ? null : Mouse.current;     // 모바일: 터치가 마우스로도 들어오므로 마우스는 무시
            if (InputEnabled && kb != null && !touch)
            {
                if (kb.wKey.isPressed) input.y += 1;
                if (kb.sKey.isPressed) input.y -= 1;
                if (kb.dKey.isPressed) input.x += 1;
                if (kb.aKey.isPressed) input.x -= 1;
                sprint = false;     // v10: 달리기 없음 (20.1)
                slideHeld = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;                        // v19: Shift = 슬라이딩만
                // v19: 같은 방향키 두 번 = 구르기. 슬라이딩 중의 A/D 두드리기(방향 조절)는 세지 않는다
                if (slideHeld || SlideBlocksFire) _tapKey = -1;
                else
                {
                    bool w2 = DoubleTap(0, kb.wKey.wasPressedThisFrame), a2 = DoubleTap(1, kb.aKey.wasPressedThisFrame);
                    bool s2 = DoubleTap(2, kb.sKey.wasPressedThisFrame), d2 = DoubleTap(3, kb.dKey.wasPressedThisFrame);
                    rollPressed = w2 || a2 || s2 || d2;
                }
                jumpPressed = kb.spaceKey.wasPressedThisFrame;                                                // v13: Space 점프
                // 2026-12-12: 재장전 없음 (R 제거). Q = 1·2번 무기 빠른 교체 (쿼터뷰 회전 보조 키는 Z/C로 옮김)
                if (kb.qKey.wasPressedThisFrame) slotPressed = 6;
                if (kb.digit1Key.wasPressedThisFrame || kb.numpad1Key.wasPressedThisFrame) slotPressed = 1;
                // v17 (33.1): 1·2 주무기, 3 권총, 4 투척, 7 물고기 · 8 오징어 · 9 새우. 내부 코드: 1 주무기1 / 4 주무기2 / 2 권총 / 5 투척 / 3 물고기 / 8 오징어 / 9 새우 / 6 빠른 교체
                else if (kb.digit2Key.wasPressedThisFrame || kb.numpad2Key.wasPressedThisFrame) slotPressed = 4;
                else if (kb.digit3Key.wasPressedThisFrame || kb.numpad3Key.wasPressedThisFrame) slotPressed = 2;
                else if (kb.digit4Key.wasPressedThisFrame || kb.numpad4Key.wasPressedThisFrame) slotPressed = 5;
                else if (kb.digit7Key.wasPressedThisFrame || kb.numpad7Key.wasPressedThisFrame) slotPressed = 3;
                else if (kb.digit8Key.wasPressedThisFrame || kb.numpad8Key.wasPressedThisFrame) slotPressed = 8;
                else if (kb.digit9Key.wasPressedThisFrame || kb.numpad9Key.wasPressedThisFrame) slotPressed = 9;
            }
            if (mouse != null)
            {
                mouseScreen = VirtualCursor.Position;     // 2026-12-10: 쿼터뷰도 잠금 + 가상 커서
                var gcx = GameController.Instance;
                fireHeld = InputEnabled && mouse.leftButton.isPressed && !GameHUD.IsPointerOverUi(mouseScreen) && !PartyManager.IsPointerOverUi(mouseScreen)
                           && !(gcx != null && (gcx.ShowMinimap || gcx.ShowInventory)) && !GameHUD.LootVisible;     // 전체 맵·장비창·가방 창이 열려 있으면 사격 안 함
            }
#endif
            // 모바일 트윈 스틱 (19.10): 왼쪽 = 이동(끝까지 밀면 달리기), 오른쪽 = 조준(밀고 있으면 사격)
            Vector2 touchAim = Vector2.zero;
            if (touch && InputEnabled)
            {
                var tc = TouchControls.Instance;
                input = tc.Move;
                sprint = false;     // v10: 달리기 없음
                rollPressed = tc.ConsumeRoll();
                slideHeld = tc.Sprint;      // v17: 스틱을 끝까지 밀면 슬라이딩
                jumpPressed = tc.ConsumeJump();
                slotPressed = tc.ConsumeSlot();
                touchAim = tc.Aim;
                fireHeld = tc.Fire && !(GameController.Instance != null && GameController.Instance.ShowMinimap);
            }
            if (IsDowned || Falling) { sprint = false; slideHeld = false; rollPressed = false; slotPressed = 0; fireHeld = false; reloadPressed = false; jumpPressed = false; adsHeld = false; }
            // 저격총 조준경 (케로로팡팡): 저격총을 들고 E(숄더뷰 상태) → 1인칭 조준경, 매우 느리게 이동. 조준경 없이 쏘면 크게 빗나간다 (CameraRig.Scope)
            bool scopeHeld = CameraRig.Scope;
            // 마우스 잠금이 풀린 동안의 클릭은 다시 잠그는 데만 쓴다 (사격 안 함). 다시 잠긴 뒤에도 버튼을 한 번 뗄 때까지 쏘지 않는다
            if (!touch && CameraRig.WantLock && !CameraRig.PointerLocked) { fireHeld = false; _fireBlockUntilRelease = true; }
            if (_fireBlockUntilRelease)
            {
                if (!fireHeld) _fireBlockUntilRelease = false;
                fireHeld = false;
            }
            // 2026-12-12: 기관총은 쏘는 동안 제자리 (이동·구르기 불가, 점프는 가능)
            var stw = GameSession.MyWeapon;
            StationaryFiring = fireHeld && !_grenadeMode && stw != null && (stw.SpinUpMs > 0 || stw.Cls == 4) && !stw.MoveFire;     // v17: 예열이 없어도 기관총은 제자리 (경량화면 이동 가능)
            // 2026-12-12 (29.7): 유탄 곡사를 누르고 있는 동안(짧은 직사 판정 시간 이후)은 이동·구르기 불가
            if (!_grenadeMode && _lobHoldStart >= 0f && Time.time - _lobHoldStart >= GameSession.LobHoldSeconds && !(stw != null && stw.DirectOnly)) StationaryFiring = true;
            if (StationaryFiring) { input = Vector2.zero; rollPressed = false; }
            Vector2 rawInput = input;      // v17 슬라이딩: 화면 기준 WASD 그대로 (W/S = 가속·브레이크, A/D = 방향 전환)
            // v13: 이동 입력은 지금 시점의 방향 기준 (W = 카메라 앞). 쿼터뷰를 오른쪽 버튼으로 돌리면 그 방향 (24.1)
            if (input.sqrMagnitude > 0f && Mathf.Abs(Mathf.DeltaAngle(CameraRig.MoveYaw, 0f)) > 0.01f)
            {
                float yr = CameraRig.MoveYaw * Mathf.Deg2Rad;
                var fwd = new Vector2(Mathf.Sin(yr), Mathf.Cos(yr));
                var right = new Vector2(Mathf.Cos(yr), -Mathf.Sin(yr));
                input = right * input.x + fwd * input.y;
            }
            CameraRig.Ads = adsHeld;
            CameraRig.AdsSniper = adsHeld && CameraRig.IsScopeWeapon(GameSession.MyWeapon);
            UpdateReload(reloadPressed);
            HasMoveInput = input.sqrMagnitude > 0.0025f;

            // 조준 (구르는 중에도 갱신)
            Vector2 aimDir = new Vector2(Mathf.Cos(_aim * Mathf.Deg2Rad), Mathf.Sin(_aim * Mathf.Deg2Rad));
            Vector3 ground = default;
            Vector3 aimPoint = default;     // v13: 수류탄 투척 지점 (쿼터뷰 = 커서 지면, 숄더뷰 = 가운데 레이가 닿은 곳)
            bool hasAimPoint = false;
            // 쿼터뷰: 가상 커서 레이가 처음 닿는 곳(적 몸통·윗면·벽, 없으면 지면). 숄더뷰와 같은 레이캐스트 → E 전환 때 같은 지점을 조준
            // 시점 전환 연출 중에는 카메라가 움직이므로 조준 방향을 그대로 둔다
            bool transitioning = CameraRig.Transitioning;
            bool hasGround = !touch && !shoulder && !transitioning && Rig != null && Rig.ScreenAimPoint(mouseScreen, out ground);
            if (shoulder)
            {
                // 숄더뷰·조준경 (24.1): 조준점은 화면 가운데 고정. 가운데 레이가 처음 닿는 곳을 향해 수평 방향으로 쏜다
                // 2026-12-12: 전환 연출 중에도 도착할 숄더뷰 시점의 가운데 레이로 (E 직후 바로 쏴도 기울기·방향이 맞다)
                Rig.ShoulderCenterAimPoint(out var ap);
                aimPoint = ap; hasAimPoint = true;
                var d = new Vector2(ap.x - _pos.x, ap.z - _pos.y);
                if (d.sqrMagnitude < 2.25f)
                {
                    float yr = CameraRig.Yaw * Mathf.Deg2Rad;
                    d = new Vector2(Mathf.Sin(yr), Mathf.Cos(yr));
                }
                aimDir = d.normalized;
                _aim = Mathf.Repeat(Mathf.Atan2(aimDir.y, aimDir.x) * Mathf.Rad2Deg, 360f);
            }
            else if (touch)
            {
                // 오른쪽 스틱 방향, 놓으면 이동 방향을 본다
                var d = touchAim.sqrMagnitude > 0.01f ? touchAim : (HasMoveInput ? input : Vector2.zero);
                if (d.sqrMagnitude > 0.0001f)
                {
                    aimDir = d.normalized;
                    _aim = Mathf.Repeat(Mathf.Atan2(aimDir.y, aimDir.x) * Mathf.Rad2Deg, 360f);
                }
            }
            else if (hasGround)
            {
                var d = new Vector2(ground.x - _pos.x, ground.z - _pos.y);
                if (d.sqrMagnitude > 0.01f)
                {
                    aimDir = d.normalized;
                    _aim = Mathf.Repeat(Mathf.Atan2(aimDir.y, aimDir.x) * Mathf.Rad2Deg, 360f);
                }
            }

            if (hasGround) { aimPoint = ground; hasAimPoint = true; }
            // v15 (game-spec 27.2): 탄은 총구(발 + 1.3m)에서 조준 지점 높이를 향한다 — 서버도 이 기울기로 바닥 정지·몸통 높이를 판정한다.
            //  쿼터뷰: 바닥을 가리키면 그 바닥 + 1.3m (같은 높이끼리는 수평, 높은 곳에서는 커서 지점 가슴 높이로). 숄더뷰: 레이가 닿은 실제 높이
            if (hasAimPoint)
            {
                float floorY = ObstacleMap.FloorAt(Mathf.FloorToInt(aimPoint.x), Mathf.FloorToInt(aimPoint.z));
                bool onGround = aimPoint.y <= floorY + 0.15f;
                _aimTargetY = !shoulder && onGround ? floorY + ObstacleMap.MuzzleHeight : aimPoint.y;
                _aimTargetDist = Vector2.Distance(_pos, new Vector2(aimPoint.x, aimPoint.z));
            }
            else if (!transitioning) { _aimTargetY = _vs.Y + 1.3f; _aimTargetDist = 0f; }     // 숄더뷰 → 쿼터뷰 전환 중에는 마지막 조준 높이 유지
            if (slotPressed == 1 || slotPressed == 2 || slotPressed == 4) { _grenadeMode = false; SwitchWeapon((byte)slotPressed); }
            else if (slotPressed == 6) QuickSwap();
            else if (slotPressed == 3 || slotPressed == 8 || slotPressed == 9) { _grenadeMode = false; UseHeal(slotPressed == 3 ? 1 : slotPressed == 8 ? 2 : 3); }
            else if (slotPressed == 5) ToggleGrenade();
            // 구르기 방향 = 키보드 이동 방향, 입력이 없으면 마지막 이동 방향(한 번도 안 움직였으면 조준 방향) (21.5)
            if (HasMoveInput) _lastMoveDir = input.normalized;
            if (rollPressed && !IsRolling && !SlideBlocksFire && CanRoll)
                StartRoll(HasMoveInput ? input.normalized : (_lastMoveDir.sqrMagnitude > 0.5f ? _lastMoveDir : aimDir));
            if (jumpPressed && CanJump) StartJump();
            UpdateSlideState(slideHeld, input, rawInput, scopeHeld);

            if (_kbDur > 0f && Time.time - _kbStart < _kbDur + 0.2f)
            {
                // v13 넉백 (25.4): 서버가 정한 도착점까지 미끄러진다. 입력 무시, 중력은 그대로
                float k = Mathf.Clamp01((Time.time - _kbStart) / _kbDur);
                _pos = Vector2.Lerp(_kbFrom, _kbTo, k);
                _vel = Vector2.zero;
                ObstacleMap.Fall(ref _vs, dt);
                ObstacleMap.Settle(ref _vs, ObstacleMap.FootFloor(_pos.x, _pos.y, GameSession.CharacterRadius - 0.1f));
                if (k >= 1f) { _kbDur = 0f; _forceSend = true; }
            }
            else if (Falling)
            {
                // v14 낙하 (26.2): 벽·높이 판정 없이 수평으로만, 맵 안
                _vel = HasMoveInput ? input.normalized * GameSession.BrFallSpeed : Vector2.zero;
                _pos += _vel * dt;
                _pos.x = Mathf.Clamp(_pos.x, 2f, ObstacleMap.SizeX - 2f);
                _pos.y = Mathf.Clamp(_pos.y, 2f, ObstacleMap.SizeZ - 2f);
                _vs = new ObstacleMap.VState { Y = 0f, Vy = 0f, Air = false };
            }
            else if (IsRolling)
            {
                float k = Mathf.Clamp01((Time.time - _rollStart) / _rollSeconds);
                _pos = Vector2.Lerp(_rollFrom, _rollTo, GameSession.RollProgress(k));
                _vel = Vector2.zero;
                if (k >= 1f)
                {
                    _rollStart = -10f; _forceSend = true;
                    // v13: 구르기 끝 - 발밑이 낮으면 떨어지기 시작 (서버와 같음)
                    ObstacleMap.Settle(ref _vs, ObstacleMap.FootFloor(_pos.x, _pos.y, GameSession.CharacterRadius - 0.1f));
                }
            }
            else if (_sliding || _slideTail) SlideMove(rawInput, input, touch, dt);
            else
            {
                // 붕대 사용 중: 달리기 불가, 걷기 속도의 절반 (21.4). 스태미나가 바닥나면 회복될 때까지 걷기 (19.8). 빈사: 기어가기
                IsSprinting = sprint && HasMoveInput && !_usingBandage && !_exhausted && _stamina > 0f && !IsDowned;
                // v10: 무기 이동속도 배율 × 민병대 (20.3, 20.5)
                var mw = GameSession.MyWeapon;
                float wmul = (mw != null ? mw.MoveMult : 1f) * GameSession.MilitiaMultNow() * GameSession.GearWalkMult * GameSession.SlowMult;     // v17 방탄판·발·둔화
                float speed = IsDowned ? GameSession.DownedSpeed
                            : GameSession.MoveSpeed * wmul * (_usingBandage ? GameSession.EatMoveMult : (IsSprinting ? GameSession.SprintMultiplier : 1f));
                if (scopeHeld) speed *= ScopeMoveMult;
                float mag = Mathf.Clamp01(input.magnitude);
                if (!touch && HasMoveInput) mag = 1f;
                _vel = HasMoveInput ? input.normalized * speed * (IsSprinting ? 1f : Mathf.Max(mag, 0.35f)) : Vector2.zero;
                MoveWithCollision(_vel * dt, dt);
            }
            UpdateStamina(dt);
            _view.Sliding = _sliding;       // v19: Shift를 떼면 감속하는 동안(꼬리) 일어나는 동작이 나온다
            CameraRig.SlideSpeed01 = SlideSpeed01;
            _view.SetPosition(_pos.x, _pos.y, _vs.Y);
            _view.SetAim(_aim);

            if (_usingBandage && Time.time - _bandageStart > UseSeconds + 1.5f) _usingBandage = false;   // 서버 응답 없음 (가득 참 등)

            if (!IsRolling && !IsKnockedBack) SendMoveIfNeeded();

            // v10 기관총 예열 (20.2): 누르고 있는 동안 회전, 1초 뒤부터 연사. 손을 떼거나 재장전·구르기·빈사면 멈춤
            var fw = GameSession.MyWeapon;
            bool wantSpin = fireHeld && !IsRolling && !IsDowned && !GameSession.Reloading && fw != null && fw.SpinUpMs > 0 && CurrentAmmo() > 0;
            if (wantSpin && !_spinning) StartSpin();
            else if (!wantSpin && _spinning) StopSpin();
            bool spinReady = fw == null || fw.SpinUpMs == 0 || (_spinning && Time.time - _spinStart >= fw.SpinUpMs / 1000f);
            bool firePressed = fireHeld && !_fireHeldPrev;
            _fireHeldPrev = fireHeld;
            bool actBlocked = IsRolling || IsKnockedBack || IsDowned || Falling || !InputEnabled || SlideBlocksFire;     // v17: 슬라이딩 중 사격·투척 불가
            if (_grenadeMode)
            {
                // 2026-12-11: 수류탄은 무기처럼 — 3으로 들고(손에 수류탄), 좌클릭을 누르는 동안 조준 방향으로 궤적이 보이며
                // 착탄 거리가 4m ↔ 최대 거리를 오가고, 떼는 순간 그 거리로 던진다. 다 쓰면 총으로 돌아간다. 착탄 범위 원은 보여 주지 않는다
                var gw = GameSession.ThrowWeapon;
                if (gw == null || GameSession.Grenades == 0 || IsDowned) { _grenadeMode = false; _grenadeHoldStart = -1f; _preview.Hide(); }
                else
                {
                    if (firePressed && !actBlocked && Time.time - _lastThrowTime >= GameSession.ThrowCooldown) _grenadeHoldStart = Time.time;
                    if (_grenadeHoldStart >= 0f)
                    {
                        float held = Time.time - _grenadeHoldStart + GameSession.LobHoldSeconds;     // 누르자마자 4m부터
                        Vector2 lobTgt = _pos + aimDir * LobDistance(held, gw.LobRange);
                        if (actBlocked) { _grenadeHoldStart = -1f; _preview.Hide(); }
                        else if (fireHeld) ShowLobPreview(lobTgt, 0f);
                        else { _grenadeHoldStart = -1f; ThrowGrenade(gw, lobTgt); }
                    }
                    else _preview.Hide();
                }
            }
            else if (fw != null && fw.Kind == 1)
            {
                // v13 유탄발사기 (25.2, 케로로팡팡 바주카): 짧게 = 직사, 길게 = 착탄 거리가 4m ↔ 최대 거리를 오가다 손을 떼면 곡사
                bool canShoot = !actBlocked && Time.time >= _nextFireTime && SlotReady && !GameSession.Reloading && CurrentAmmo() > 0;
                if (firePressed && canShoot) _lobHoldStart = Time.time;
                if (_lobHoldStart >= 0f)
                {
                    float held = Time.time - _lobHoldStart;
                    if (actBlocked || GameSession.Reloading || CurrentAmmo() == 0) { _lobHoldStart = -1f; _preview.Hide(); }
                    else if (fireHeld)
                    {
                        if (held >= GameSession.LobHoldSeconds && !fw.DirectOnly) ShowLobPreview(_pos + aimDir * LobDistance(held, fw.LobRange), fw.BlastRadius);
                    }
                    else
                    {
                        // v17: 직사포는 길게 눌러도 직사, 곡사포는 짧게 눌러도 곡사(가장 가까운 거리)
                        if (!fw.LobOnly && (fw.DirectOnly || held < GameSession.LobHoldSeconds)) Fire(aimDir);
                        else LaunchLob(fw, _pos + aimDir * LobDistance(held, fw.LobRange));
                        _lobHoldStart = -1f;
                        _preview.Hide();
                    }
                }
                if (fireHeld && _lobHoldStart < 0f && !GameSession.Reloading && CurrentAmmo() == 0 && fw.MagazineSize > 0) StartReload();
            }
            else
            {
                if (_lobHoldStart >= 0f) { _lobHoldStart = -1f; _preview.Hide(); }
                if (fireHeld && !IsRolling && !IsKnockedBack && !IsDowned && !Falling && !SlideBlocksFire && Time.time >= _nextFireTime && SlotReady && spinReady && !GameSession.Reloading && CurrentAmmo() > 0) Fire(aimDir);
                else if (fireHeld && !GameSession.Reloading && CurrentAmmo() == 0 && fw != null && fw.MagazineSize > 0) StartReload();
            }
            if (!_grenadeMode && _lobHoldStart < 0f) _preview.Hide();
            _view.HoldGrenade = _grenadeMode;
            _view.ThrowReady = _grenadeMode && _grenadeHoldStart >= 0f;     // 누르는 동안 팔을 뒤로 젖힌다

            if (SlideBlocksFire) ShowAimLine(false, default, default, 0);
            else UpdateAimLine(hasGround, ground, aimDir);
        }

        ////////////////////////////////////////////////////////////////
        // 무기 전환 · 붕대 · 구르기
        ////////////////////////////////////////////////////////////////
        // 서버와 같은 규칙 (BattleContent 스태미나): 달리는 동안 초당 20 감소, 쓰지 않은 지 0.8초 뒤 초당 25 회복
        void UpdateStamina(float dt)
        {
            if (IsSprinting)
            {
                _stamina -= GameSession.StaminaSprintPerSec * dt;
                _staminaUsedAt = Time.time;
                if (_stamina <= 0f) { _stamina = 0f; _exhausted = true; }
            }
            else if (Time.time - _staminaUsedAt >= GameSession.StaminaRegenDelay)
            {
                _stamina = Mathf.Min(GameSession.StaminaMax, _stamina + GameSession.StaminaRegenPerSec * dt);
            }
            if (_exhausted && _stamina >= GameSession.StaminaResume) _exhausted = false;
        }

        ////////////////////////////////////////////////////////////////
        // v13 곡사 · 투척 · 넉백 (game-spec 25장)
        ////////////////////////////////////////////////////////////////
        /// <summary>곡사 거리: 누른 지 LobHoldSeconds 뒤부터 4m에서 시작해 최대 거리까지 LobCycleSeconds 주기로 오간다</summary>
        static float LobDistance(float held, float range)
        {
            float t = Mathf.Max(0f, held - GameSession.LobHoldSeconds);
            float k = 0.5f - 0.5f * Mathf.Cos(2f * Mathf.PI * t / GameSession.LobCycleSeconds);
            return Mathf.Lerp(GameSession.LobMinDist, Mathf.Max(GameSession.LobMinDist, range), k);
        }

        Vector2 ClampRange(Vector2 tgt, float range)
        {
            var d = tgt - _pos;
            return d.magnitude > range ? _pos + d.normalized * range : tgt;
        }

        Vector3 LobFrom() => new Vector3(_pos.x, _vs.Y + 1.3f, _pos.y);
        static Vector3 LobTo(Vector2 land) => new Vector3(land.x, ObstacleMap.FloorAt(Mathf.FloorToInt(land.x), Mathf.FloorToInt(land.y)) + 0.15f, land.y);

        /// <summary>곡사 끝점 (3D): 유탄이 벽에 맞으면 맞은 높이, 그 외(수류탄은 벽 앞 바닥으로 떨어짐)는 바닥</summary>
        Vector3 LobEnd(Vector2 tgt, bool launcher)
        {
            var hit = ObstacleMap.LobTrace(_pos, tgt, _vs.Y);
            var p = LobTo(hit.Pos);
            if (hit.Wall && launcher) p.y = hit.WallY;
            return p;
        }

        void ShowLobPreview(Vector2 tgt, float radius)
        {
            // 궤적은 벽에 맞는 자리까지 보여 준다 (유탄은 거기서 폭발, 수류탄은 거기서 바닥으로 떨어진다)
            _preview.Show(LobFrom(), LobEnd(tgt, true), radius);
        }

        /// <summary>Q: 1(특수 무기) ↔ 2(권총) 빠른 교체. 수류탄을 들고 있으면 들고 있던 총으로 돌아간다. 특수 무기가 없으면 그대로</summary>
        void QuickSwap()
        {
            if (_grenadeMode) { _grenadeMode = false; _grenadeHoldStart = -1f; _preview.Hide(); return; }
            // v17: 방금 들었던 총으로. 없으면 다른 주무기 → 권총
            byte cur = GameSession.Equipped, to = _lastSlot;
            if (to == cur || GameSession.GunOf(to) == 0)
            {
                to = cur;
                foreach (byte s in new[] { GameSession.SlotSpecial, GameSession.SlotMain2, GameSession.SlotPistol })
                    if (s != cur && GameSession.GunOf(s) != 0) { to = s; break; }
            }
            SwitchWeapon(to);
        }

        void ToggleGrenade()
        {
            if (_grenadeMode) return;      // 이미 들고 있음 (무기처럼: 1·2·4로 바꾼다)
            if (GameSession.ThrowWeapon == null || GameSession.Grenades == 0 || IsDowned) return;
            _grenadeMode = true;
            _lobHoldStart = -1f;
            _grenadeHoldStart = -1f;
            StopSpin();
        }

        /// <summary>곡사·투척 보내기: 착탄 지점은 서버가 같은 규칙(LobLanding)으로 다시 계산한다. 내 화면은 바로 날린다 (SC_LOB은 나에게 오지 않는다)</summary>
        void SendLob(WeaponDef w, Vector2 tgt, float fuseSec)
        {
            var end = LobEnd(tgt, w.Kind == 1);       // 유탄: 벽에 맞은 높이 / 수류탄: 벽 앞 바닥
            var land = new Vector2(end.x, end.z);
            var trace = ObstacleMap.LobTrace(_pos, tgt, _vs.Y);
            Vector3? wallHit = trace.Wall && (w.Kind == 2 || w.Kind == 3) ? new Vector3(land.x, trace.WallY, land.y) : (Vector3?)null;    // 수류탄: 벽에 맞고 툭
            float flight = GameSession.LobFlightMs(Vector2.Distance(_pos, land), w.Range) / 1000f;
            _shotSeq++;
            NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_LOB)
                .WriteUInt32(_shotSeq).WriteByte(w.Id)
                .WriteFloat(_pos.x).WriteFloat(_pos.y)
                .WriteFloat(tgt.x).WriteFloat(tgt.y)
                .WriteUInt32(SendTimeMs()));
            Explosives.SpawnLob(LobFrom(), end, flight, fuseSec, w.Kind == 2 || w.Kind == 3, 0f, wallHit);     // 2026-12-11: 착탄 범위 원 없음
            if (GameSession.Practice && PracticeRange.Instance != null)     // 연습장: 서버 대신 착탄(+지연) 뒤 폭발 (유탄 벽 맞음 = 그 높이)
                PracticeRange.Instance.ScheduleExplosion(end.y > LobTo(land).y + 0.05f ? end : end + Vector3.up * 0.15f, w, flight + fuseSec);
            CancelBandage();
            LastFireTime = Time.time;
            GameSession.MilitiaStart = -100f; GameSession.MilitiaStartMs = -1; _view.MilitiaStart = -100f;
        }

        void LaunchLob(WeaponDef w, Vector2 tgt)
        {
            if (w.MagazineSize > 0 && GameSession.Ammo[GameSession.AmmoSlot] > 0) GameSession.Ammo[GameSession.AmmoSlot]--;
            StartCooldown(w);
            _view.MuzzleFlash();
            SendLob(w, tgt, 0f);
            SoundManager.Play(SoundManager.Shotgun, 0.8f);
            if (w.MagazineSize > 0 && GameSession.Ammo[GameSession.AmmoSlot] == 0) StartReload();
        }

        void ThrowGrenade(WeaponDef gw, Vector2 tgt)
        {
            _lastThrowTime = Time.time;
            _view.PlayThrow();
            byte throwId = gw.Id;
            if (GameSession.Grenades > 0) GameSession.Grenades--;
            // 연습장: 칸이 비면 인벤토리의 같은 종류로 채운다 (온라인은 서버 SC_INVENTORY)
            if (GameSession.Practice && GameSession.Grenades == 0)
            {
                int have = 0; foreach (var s in GameSession.Inv) if (s.Id == throwId) have += s.Count;
                var td = GameSession.Item(throwId);
                int take = System.Math.Min(have, td != null ? td.Stack : 3);
                if (take > 0 && GameSession.RemoveLocal(throwId, take)) GameSession.SetThrowSlot(throwId, take);
            }
            SendLob(gw, tgt, gw.Kind == 3 ? GameSession.SmokeFuseSeconds : GameSession.GrenadeFuseSeconds);
            SoundManager.Play(SoundManager.Step, 0.8f);
            if (GameSession.Grenades == 0) _grenadeMode = false;     // 다 쓰면 총으로
            _preview.Hide();
        }

        /// <summary>SC_KNOCKBACK(본인): 서버가 정한 도착점까지 dur초 동안 미끄러진다. 구르기·곡사·붕대 취소</summary>
        public void StartKnockback(Vector2 from, Vector2 to, float dur)
        {
            _kbFrom = from; _kbTo = to;
            _kbStart = Time.time;
            _kbDur = Mathf.Max(0.05f, dur);
            _rollStart = -10f;
            _lobHoldStart = -1f;
            _preview.Hide();
            CancelBandage();
            if (_vs.Vy > 0f) _vs.Vy = 0f;
            _view.PlayLand();
        }

        public const float ScopeMoveMult = 0.3f;
        byte _lastSlot = GameSession.SlotPistol;

        void SwitchWeapon(byte slot)
        {
            if (GameSession.GunOf(slot) == 0) return;
            if (slot == GameSession.Equipped) return;
            _lastSlot = GameSession.Equipped;
            CancelBandage();
            StopSpin();
            GameSession.Reloading = false;      // v10: 무기를 바꾸면 재장전 취소 (서버와 같음)
            GameSession.Equipped = slot;
            GameSession.WeaponId = GameSession.GunOf(slot);
            _view.WeaponId = GameSession.WeaponId;
            _nextFireTime = Mathf.Max(_nextFireTime, Time.time + 0.15f);
            NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_SWITCH_WEAPON).WriteByte(slot));
            if (GameSession.Practice && PracticeRange.Instance != null) PracticeRange.Instance.OnSwitchWeapon();
        }

        /// <summary>v17 소모품 (33.6): level 1 물고기(7) / 2 오징어(8) / 3 새우(9)</summary>
        void UseHeal(int level)
        {
            if (IsDowned) return;
            var d = GameSession.HealItem(level);
            if (d == null || _usingBandage || IsRolling || _vs.Air || GameSession.CountInv(d.Id) == 0 || GameSession.Hp >= GameSession.MaxHp) return;
            if (level >= 2 && GameSession.GearFx(GameSession.Fx.BeakPicky) != null) return;      // 편식
            _usingBandage = true;
            _bandageStart = Time.time;
            UseSeconds = GameSession.UseSeconds(d);
            UsingItem = d.Id;
            NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_USE_ITEM).WriteByte(d.Id));
            SoundManager.Play(SoundManager.Bandage);
        }

        ////////////////////////////////////////////////////////////////
        // v17 슬라이딩 (game-spec 30장)
        ////////////////////////////////////////////////////////////////
        float WalkSpeedNow()
        {
            var mw = GameSession.MyWeapon;
            return GameSession.MoveSpeed * (mw != null ? mw.MoveMult : 1f) * GameSession.MilitiaMultNow() * GameSession.GearWalkMult * GameSession.SlowMult;
        }

        /// <summary>Shift를 누르고 있고 움직이는 중이면 바로 슬라이딩 시작 (구르는 중이면 끝난 뒤), 떼면 걷기 속도까지 줄어드는 꼬리로</summary>
        void UpdateSlideState(bool held, Vector2 worldInput, Vector2 rawInput, bool scopeHeld)
        {
            bool can = held && InputEnabled && !IsDowned && !Falling && !_usingBandage && !StationaryFiring && !IsKnockedBack;     // 조준경 중이어도 (슬라이딩 중에는 숄더뷰)
            if (IsDowned || Falling) _slideTail = false;
            float walk = WalkSpeedNow();
            if (!_sliding && can && !IsRolling && !_vs.Air && HasMoveInput)
            {
                _sliding = true;
                if (!_slideTail) _slideSpeed = Mathf.Min(walk, GameSession.SlideStartSpeed);       // 느리게 출발해 W로 점점 빨라진다
                _slideTail = false;
                _slideLaunchInput = rawInput.y > 0.1f ? Vector2.zero : rawInput;
                var d = worldInput.normalized;
                _slideHeading = Mathf.Repeat(Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg, 360f);
                _grenadeHoldStart = -1f; _lobHoldStart = -1f;
                StopSpin();
                _forceSend = true;
            }
            else if (_sliding && !can)
            {
                _sliding = false;
                _slideTail = _slideSpeed > walk * 1.05f;
                _forceSend = true;
            }
            // 슬라이딩 중에는 숄더뷰 (카메라가 진행 방향 뒤를 따라간다, CameraRig.ForceShoulder)
            CameraRig.ForceShoulder = _sliding;
            CameraRig.SlideYaw = _slideHeading;
        }

        /// <summary>자동차처럼: W 가속(최대 걷기 × sprint_multiplier) · S 브레이크 · 아무것도 안 누르면 천천히 감속 · A/D 방향 전환(빠를수록 잘 돈다).
        /// 터치는 스틱 방향으로 돈다. 벽에 막히면 막힌 성분만큼 느려지고 벽을 따라 미끄러진다</summary>
        void SlideMove(Vector2 rawInput, Vector2 worldInput, bool touch, float dt)
        {
            float walk = WalkSpeedNow();
            float maxS = walk * GameSession.SprintMultiplier * GameSession.SlideTopMult;     // v17 지느러미
            if (_sliding)
            {
                float thr, steer;
                if (touch)
                {
                    thr = HasMoveInput ? 1f : 0f;
                    float want = Mathf.Atan2(worldInput.x, worldInput.y) * Mathf.Rad2Deg;
                    steer = HasMoveInput ? Mathf.Clamp(Mathf.DeltaAngle(_slideHeading, want) / 30f, -1f, 1f) : 0f;
                }
                else
                {
                    if (_slideLaunchInput != Vector2.zero && rawInput != _slideLaunchInput) _slideLaunchInput = Vector2.zero;
                    bool launch = _slideLaunchInput != Vector2.zero;
                    thr = launch ? 1f : rawInput.y;
                    steer = launch ? 0f : rawInput.x;
                }
                if (!_vs.Air)
                {
                    if (thr > 0.1f) _slideSpeed = Mathf.Min(maxS, _slideSpeed + GameSession.SlideAccelAt(_slideSpeed) * dt);
                    else if (thr < -0.1f) _slideSpeed = Mathf.Max(0f, _slideSpeed - GameSession.SlideBrakeDecel * dt);
                    else _slideSpeed = Mathf.Max(0f, _slideSpeed - GameSession.SlideCoastDecel * dt);
                }
                if (_slideSpeed > maxS) _slideSpeed = Mathf.Max(maxS, _slideSpeed - GameSession.SlideExitDecel * dt);     // 무기 교체로 최대 속도가 줄었을 때
                float turn = GameSession.SlideTurnDegPerSec * Mathf.Clamp01(_slideSpeed / GameSession.SlideFullTurnSpeed);
                _slideHeading = Mathf.Repeat(_slideHeading + Mathf.Clamp(steer, -1f, 1f) * turn * dt, 360f);
            }
            else
            {
                _slideSpeed = Mathf.Max(walk, _slideSpeed - GameSession.SlideExitDecel * dt);
                if (_slideSpeed <= walk * 1.05f) { _slideTail = false; _forceSend = true; }
            }
            IsSprinting = true;
            float hr = _slideHeading * Mathf.Deg2Rad;
            _vel = new Vector2(Mathf.Sin(hr), Mathf.Cos(hr)) * _slideSpeed;
            MoveWithCollision(_vel * dt, dt);
            float actual = _vel.magnitude;      // 벽에 막힌 성분은 0이 된다
            if (actual < _slideSpeed - 0.01f)
            {
                _slideSpeed = actual;
                if (actual > 0.1f) _slideHeading = Mathf.Repeat(Mathf.Atan2(_vel.x, _vel.y) * Mathf.Rad2Deg, 360f);
            }
            // 몸·조준은 진행 방향 (원격 화면도 이 방향으로 엎드려 미끄러진다)
            _aim = Mathf.Repeat(90f - _slideHeading, 360f);
        }

        void StartRoll(Vector2 dir)
        {
            if (dir.sqrMagnitude < 0.01f) return;
            dir.Normalize();
            _slideTail = false;
            CancelBandage();
            GameSession.Reloading = false;      // v10.2: 구르면 재장전이 끊긴다 (서버와 같음, 20.15)
            // 서버와 같은 계산: 0.25m 단위 직진, 엄폐물(반지름 그대로)에 닿으면 그 앞에서 멈춤
            StopSpin();
            float dist = GameSession.RollDistanceNow;   // v17 발 - 스프링.  거리 고정 (GameSession.RollDistance, 서버 roll_distance)
            int steps = Mathf.Max(1, Mathf.CeilToInt(dist / 0.25f));
            float stepLen = dist / steps;
            Vector2 c = _pos;
            for (int i = 0; i < steps; i++)
            {
                var n = Clamp(c + dir * stepLen);
                if (ObstacleMap.CircleBlockedAt(n.x, n.y, GameSession.CharacterRadius, _vs.Y)) break;     // v13: 높이 기준 (윗면 위에서 구르기)
                c = n;
            }
            _rollFrom = _pos;
            _rollTo = c;
            _rollStart = Time.time;
            _rollSeconds = GameSession.RollSeconds;
            _stamina = Mathf.Max(0f, _stamina - GameSession.StaminaRoll);
            _staminaUsedAt = Time.time;
            if (_stamina <= 0f) _exhausted = true;
            _view.PlayRoll(dir, 0f, _rollSeconds);
            NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_ROLL)
                .WriteFloat(_pos.x).WriteFloat(_pos.y).WriteFloat(dir.x).WriteFloat(dir.y)
                .WriteUInt32(SendTimeMs()));
        }

        /// <summary>
        /// 엄폐물(벽·낮은 엄폐물) 충돌 이동: 0.25m·0.05초 단위로 나눠 이동하고, 막히면 X/Z 축별로 미끄러진다.
        /// 서버는 경로 중심선과 도착 원(반지름 - 0.1)으로 검증하므로 클라가 반지름 그대로 막으면 보정이 나지 않는다.
        /// v13 (24.3): 조각마다 중력을 진행하고, 발 높이 기준으로 막힘(CircleBlockedAt)·착지·떨어짐(Settle)을 판정한다.
        /// </summary>
        void MoveWithCollision(Vector2 delta, float dt)
        {
            float r = GameSession.CharacterRadius, footR = r - 0.1f;
            int steps = Mathf.Max(1, Mathf.Max(Mathf.CeilToInt(delta.magnitude / 0.25f), Mathf.CeilToInt(dt / 0.05f)));
            Vector2 step = delta / steps;
            float sdt = dt / steps;
            bool blockedX = false, blockedZ = false, stopped = false;
            for (int i = 0; i < steps; i++)
            {
                ObstacleMap.Fall(ref _vs, sdt);
                if (!stopped && step.sqrMagnitude > 0f)
                {
                    var full = Clamp(_pos + step);
                    if (Free(full, r, footR)) _pos = full;
                    else
                    {
                        var onlyX = Clamp(new Vector2(_pos.x + step.x, _pos.y));
                        var onlyZ = Clamp(new Vector2(_pos.x, _pos.y + step.y));
                        if (!blockedX && step.x != 0 && Free(onlyX, r, footR)) { _pos = onlyX; blockedZ = true; }
                        else if (!blockedZ && step.y != 0 && Free(onlyZ, r, footR)) { _pos = onlyZ; blockedX = true; }
                        else stopped = true;
                    }
                }
                ObstacleMap.Settle(ref _vs, ObstacleMap.FootFloor(_pos.x, _pos.y, footR));
            }
            if (!_vs.Air && _landTime < _lastJumpTime) { _landTime = Time.time; _view.PlayLand(); SoundManager.Play(SoundManager.Step, 0.7f); }
            // 실제 이동 방향 기준으로 속도 보고 (벽에 막히면 0)
            if (blockedX) _vel.x = 0;
            if (blockedZ) _vel.y = 0;
        }

        bool Free(Vector2 p, float r, float footR) =>
            !ObstacleMap.CircleBlockedAt(p.x, p.y, r, _vs.Y) && ObstacleMap.FootFloor(p.x, p.y, footR) <= _vs.Y + GameSession.StepHeight;

        /// <summary>v13 점프 (game-spec 24.2): 서버에 시작 위치·시각을 보내고 바로 뜬다 (서버도 같은 포물선)</summary>
        void StartJump()
        {
            CancelBandage();
            _vs.Air = true;
            _vs.Vy = GameSession.JumpVelocity;
            _lastJumpTime = Time.time;
            _view.PlayJump();
            NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_JUMP)
                .WriteFloat(_pos.x).WriteFloat(_pos.y)
                .WriteUInt32(SendTimeMs()));
            SoundManager.Play(SoundManager.Step, 0.6f);
        }

        // 이동 가능 영역: 외벽 두께 2 → [2, 월드 크기 - 2] (서버 MapConst::MinPos/MaxPosX/MaxPosZ)
        const float MinPos = 2f, MaxPosX = ObstacleMap.SizeX - 2f, MaxPosZ = ObstacleMap.SizeZ - 2f;
        static Vector2 Clamp(Vector2 p) => new Vector2(Mathf.Clamp(p.x, MinPos, MaxPosX), Mathf.Clamp(p.y, MinPos, MaxPosZ));

        static uint SendTimeMs() => (uint)(long)NetworkManager.Instance.EstServerNow;

        void SendMoveIfNeeded()
        {
            float now = Time.unscaledTime;
            float since = now - _lastSendTime;
            bool velChanged = (_vel - _lastSentVel).sqrMagnitude > 0.01f;
            bool moving = _vel.sqrMagnitude > 0 || _vs.Air;     // v13: 공중이면 100ms마다 보내 서버 높이 계산을 맞춘다
            bool aimChanged = Mathf.Abs(Mathf.DeltaAngle(_aim, _lastSentAim)) >= AimSendThreshold;

            bool send = false;
            if ((velChanged || _forceSend) && since >= MinSendInterval) send = true;
            else if ((moving || aimChanged) && since >= MoveSendInterval) send = true;
            if (!send) return;

            _moveSeq++;
            NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_MOVE)
                .WriteFloat(_pos.x).WriteFloat(_pos.y)
                .WriteFloat(_vel.x).WriteFloat(_vel.y)
                .WriteFloat(_aim)
                .WriteUInt16(_moveSeq)
                .WriteUInt32(SendTimeMs()));   // v12: 받는 쪽은 이 시각으로 보간 (game-spec 23장)
            _lastSendTime = now;
            _lastSentVel = _vel;
            _lastSentAim = _aim;
            _forceSend = false;
        }

        void Fire(Vector2 aimDir)
        {
            var w = GameSession.MyWeapon;
            if (w == null) return;
            if (GameSession.Equipped == GameSession.SlotSpecial && w.Durability > 0 && GameSession.SpecialDurability == 0) return;
            CancelBandage();
            LastFireTime = Time.time;
            StartCooldown(w);
            GameSession.MilitiaStart = -100f; GameSession.MilitiaStartMs = -1; _view.MilitiaStart = -100f;      // v10: 쏘면 민병대 끝 (서버도 같은 규칙)
            if (w.MagazineSize > 0 && GameSession.Ammo[GameSession.AmmoSlot] > 0) GameSession.Ammo[GameSession.AmmoSlot]--;
            _view.MuzzleFlash();
            GameHUD.CrosshairKick();
            _shotSeq++;
            var net = NetworkManager.Instance;
            uint viewTime = net.ViewTimeMs;

            // 흔들림 (19.2): 조준 방향 ± JitterDeg. v17: 저격총의 JitterDeg(30°)는 조준경 없이 쏠 때만, 조준경으로는 0
            Vector2 dir = aimDir;
            float jit = CameraRig.IsScopeWeapon(w) && CameraRig.Scope ? 0f : w.JitterDeg;
            if (jit > 0)
            {
                float j = Random.Range(-jit, jit) * Mathf.Deg2Rad;
                float c = Mathf.Cos(j), s = Mathf.Sin(j);
                dir = new Vector2(aimDir.x * c - aimDir.y * s, aimDir.x * s + aimDir.y * c);
            }
            byte seed = (byte)Random.Range(0, 256);
            // v15 기울기 (27.1·27.2): (조준 높이 − 총구 높이) / 조준 거리, 1.5m 안이면 수평. 0.01 단위 int8로 보내고 같은 값으로 그린다
            float muzzleY = _vs.Y + ObstacleMap.MuzzleHeight;
            int slopeRaw = _aimTargetDist > 1.5f ? Mathf.RoundToInt((_aimTargetY - muzzleY) / _aimTargetDist * 100f) : 0;
            slopeRaw = Mathf.Clamp(slopeRaw, -ObstacleMap.SlopeMax, ObstacleMap.SlopeMax);
            float slope = slopeRaw / 100f;

            net.Send(new PacketWriter(PacketType.CS_FIRE)
                .WriteUInt32(_shotSeq)
                .WriteByte(w.Id)
                .WriteFloat(_pos.x).WriteFloat(_pos.y)
                .WriteFloat(dir.x).WriteFloat(dir.y)
                .WriteUInt32(viewTime)
                .WriteByte(seed).WriteByte((byte)(sbyte)slopeRaw));

            if (GameSession.Practice && PracticeRange.Instance != null) w = PracticeRange.Instance.ShotWeapon(w);     // 총잡이 첫 발 (온라인은 서버)
            for (byte i = 0; i < w.Pellets; i++)
            {
                var p = Projectile.Spawn(GameSession.MyPlayerId, _shotSeq, i, true, _pos, GameSession.PelletDir(dir, seed, i, w.SpreadDeg), w, _vs.Y);
                p.SetVisualStart(_view.MuzzlePos, slope);
            }
            SoundManager.Play(SoundManager.FireClip(w), 0.9f);
            if (w.MagazineSize > 0 && GameSession.Ammo[GameSession.AmmoSlot] == 0) StartReload();     // 다 쓰면 자동 재장전

            // 특수 무기 내구도 (서버와 같은 규칙: 0이 되면 사라지고 권총으로)
            if (GameSession.Equipped == GameSession.SlotSpecial && w.Durability > 0)
            {
                if (GameSession.SpecialDurability > 0) GameSession.SpecialDurability--;
                if (GameSession.SpecialDurability == 0)
                {
                    GameSession.SpecialWeaponId = 0;
                    GameSession.Equipped = GameSession.SlotPistol;
                    GameSession.WeaponId = GameSession.PistolWeaponId;
                    _view.WeaponId = GameSession.WeaponId;
                }
            }
        }

        ////////////////////////////////////////////////////////////////
        // 조준선
        ////////////////////////////////////////////////////////////////
        /// <summary>조준선 길이 (game-spec 4.3): 마우스와 무관하게 고정, 벽(Wall)에서 끊김</summary>
        public const float AimLineLength = 20f;
        /// <summary>v10 (20.10): 기본 상태에서는 조준선 없음. 나중에 악세서리로 켤 예정</summary>
        public static bool AimLineAccessory = false;

        void UpdateAimLine(bool hasGround, Vector3 ground, Vector2 aimDir)
        {
            if (!AimLineAccessory) { ShowAimLine(false, default, default, 0); return; }
            if (GameSession.MyWeapon == null || !InputEnabled || aimDir.sqrMagnitude < 0.5f) { ShowAimLine(false, default, default, 0); return; }
            float len = AimLineLength;
            float t = ObstacleMap.RaycastBullet(_pos, _pos + aimDir * len);
            if (t <= 1f) len *= t;
            ShowAimLine(true, _pos, aimDir, len);
        }

        void ShowAimLine(bool show, Vector2 from, Vector2 dir, float len)
        {
            if (_aimNear == null) return;
            _aimFar.gameObject.SetActive(false);
            const float start = 0.6f;   // 캐릭터 몸 밖에서 시작
            if (!show || len < start + 0.05f) { _aimNear.gameObject.SetActive(false); return; }
            Place(_aimNear, from, dir, start, len, 0.07f);
        }

        static void Place(Transform t, Vector2 from, Vector2 dir, float a, float b, float width)
        {
            if (b - a < 0.05f) { t.gameObject.SetActive(false); return; }
            t.gameObject.SetActive(true);
            Vector2 mid = from + dir * ((a + b) * 0.5f);
            t.position = new Vector3(mid.x, 0.06f, mid.y);
            t.rotation = Quaternion.LookRotation(new Vector3(dir.x, 0, dir.y), Vector3.up);
            t.localScale = new Vector3(width, 0.02f, b - a);
        }

        ////////////////////////////////////////////////////////////////
        // v10 탄창 · 재장전 · 기관총 예열 (game-spec 20.2): 클라가 먼저 처리하고 서버는 같은 규칙으로 검증, 어긋나면 SC_AMMO
        ////////////////////////////////////////////////////////////////
        bool _spinning;
        float _spinStart;
        static int CurrentAmmo()
        {
            var w = GameSession.MyWeapon;
            if (w == null) return 0;
            return w.MagazineSize == 0 ? 1 : GameSession.Ammo[GameSession.AmmoSlot];
        }
        void UpdateReload(bool pressed)
        {
            var w = GameSession.MyWeapon;
            if (GameSession.Reloading && Time.time >= GameSession.ReloadEnd)
            {
                GameSession.Reloading = false;
                if (w != null) GameSession.Ammo[GameSession.AmmoSlot] = w.MagazineSize;
            }
            if (pressed && w != null && w.MagazineSize > 0 && GameSession.Ammo[GameSession.AmmoSlot] < w.MagazineSize) StartReload();
        }
        public void StartReload()
        {
            var w = GameSession.MyWeapon;
            if (w == null || w.MagazineSize == 0 || GameSession.Reloading || IsDowned || IsRolling) return;
            StopSpin();
            GameSession.Reloading = true;
            GameSession.ReloadStart = Time.time;
            GameSession.ReloadEnd = Time.time + w.ReloadMs / 1000f;
            NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_RELOAD).WriteByte(w.Id));
            SoundManager.Play(SoundManager.Reload, 0.8f);
        }
        void StartSpin()
        {
            _spinning = true;
            _spinStart = Time.time;
            _view.SetSpinning(true);
            NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_SPIN).WriteByte(1));
        }
        public void StopSpin()
        {
            if (!_spinning) return;
            _spinning = false;
            _view.SetSpinning(false);
            if (NetworkManager.Instance != null) NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_SPIN).WriteByte(0));
        }
    }
}
