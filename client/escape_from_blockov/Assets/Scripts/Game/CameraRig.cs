using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 2.5D 사선 시점 카메라. 대상(로컬 플레이어)을 따라간다.
    /// (2026-12-11) 쿼터뷰도 원근: 피치 20°·세로 시야각 40° (케로로팡팡 영상 측정). 대상 자리에서 화면 세로 절반 = Zoom(m)이 되는 거리,
    ///  카메라 기준 거리 + 40m부터 안개(서버 시야 3x3 섹터 = 최소 40m). Alt+[ ]로 MinZoom ~ CameraViewHalfExtent 사이 조절.
    /// game-spec 3.2: CameraViewHalfExtent = 200 (디버그 설정).
    /// v13 (game-spec 24.1): E로 숄더뷰(원근, 오른쪽 어깨 뒤) ↔ 쿼터뷰(지금 화면) 전환 (케로로팡팡 방식).
    ///  쿼터뷰: 피치 35°, 마우스 오른쪽 버튼 끌기로 회전, 탄은 커서가 가리키는 지면으로.
    ///  숄더뷰: FPS처럼 마우스 잠금·조준점 화면 가운데 고정·마우스 움직임으로 시점. E로 들어갈 때 지금 쿼터뷰 화면 방향 그대로(2026-12-12).
    ///  저격총을 들고 있으면 숄더뷰 대신 1인칭 조준경(케로로팡팡의 R). 이동은 지금 시점의 방향 기준.
    ///  숄더뷰는 캐릭터 기준 40m부터 안개, 55m에서 가림(서버 시야 3x3 섹터 = 최소 40m).
    ///  (2026-12-10) 마우스 잠금: 쿼터뷰도 게임 화면을 클릭하면 잠그고 가상 커서(VirtualCursor)로 조준한다 → 전체화면 위쪽·창 밖으로 커서가 나가지 않는다.
    ///  전체 맵·사망/결과 화면·상자 창·글자 입력·생존전 비행기에서는 풀고, 닫히면 다음 클릭에서 다시 잠근다. Esc로 풀리면 "클릭하여 계속".
    ///  숄더뷰 → 쿼터뷰로 돌아오면 가상 커서를 숄더뷰 조준 방향 지점에 놓아 에임 방향이 그대로 이어진다. Z/C = 쿼터뷰 회전(보조 키, 2026-12-12 Q → 무기 교체).
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public sealed class CameraRig : MonoBehaviour
    {
        public Transform Target;

        [Tooltip("최대 보이는 반경 (game-spec 3.2, 디버그 200)")]
        public float CameraViewHalfExtent = 200f;
        public float MinZoom = 15f;
        public float Zoom = 10f;      // 2026-12-12: 사용자 설정 (MinZoom 15 아래라 실제 거리는 15 기준)
        public float Pitch = 25f;      // 2026-12-12: 사용자 설정 (30° → 25°)
        public float QuarterFov = 40f;
        /// <summary>쿼터뷰 카메라 거리: 대상 자리에서 화면 세로 절반 = Zoom</summary>
        public float Distance => Mathf.Clamp(Zoom, MinZoom, CameraViewHalfExtent) / Mathf.Tan(QuarterFov * 0.5f * Mathf.Deg2Rad);
        /// <summary>쿼터뷰가 바라보는 높이 (발 + 0.8m)</summary>
        const float QuarterLookHeight = 0.8f;
        public float FollowSharpness = 12f;
        [Tooltip("[ ] 키 줌 속도 (로그 배율/초, 0.9 ≈ 초당 x2.5)")]
        public float ZoomSpeed = 0.9f;

        Camera _cam;
        Vector3 _focus;

        // ---- v13 숄더뷰 (game-spec 24.1) ----
        public const string PrefKey = "blockov.view.shoulder";
        /// <summary>지금 원근 시점(숄더뷰 또는 조준경)인가</summary>
        public static bool Shoulder { get; private set; }
        /// <summary>저격총 조준경: 숄더뷰 상태에서 저격총을 들고 있으면 1인칭 조준경 (E = 케로로팡팡의 R)</summary>
        public static bool Scope { get; private set; }
        /// <summary>숄더뷰 시점 (도). Yaw: Unity Y 회전 (앞 = (sin, cos)), ViewPitch: 아래가 +</summary>
        public static float Yaw, ViewPitch = 3f;
        /// <summary>쿼터뷰 방향 (오른쪽 버튼 끌기로 돌림)</summary>
        public static float QuarterYaw;
        /// <summary>이동(WASD) 기준 방향 = 지금 시점의 방향</summary>
        public static float MoveYaw => Shoulder ? Yaw : QuarterYaw;
        /// <summary>쿼터뷰에서 마우스 오른쪽 버튼으로 시점을 돌리는 중</summary>
        public static bool Rotating { get; private set; }
        /// <summary>마우스가 잠겨 있다 (숄더뷰·쿼터뷰 공통). Web은 브라우저의 실제 잠금(document.pointerLockElement)까지 본다 —
        /// stickyCursorLock 때문에 브라우저가 풀어도 Cursor.lockState는 Locked로 남아, 숄더뷰 회전이 화면 끝에서 멈추던 문제 (2026-12-17)</summary>
#if UNITY_WEBGL && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")] static extern int BlockovPointer_IsLocked();
        [System.Runtime.InteropServices.DllImport("__Internal")] static extern void BlockovPointer_RequestOnNextInput();
        static int _lockFrame = -1;
        static bool _lockCached;
        public static bool PointerLocked
        {
            get
            {
                if (_lockFrame != Time.frameCount) { _lockFrame = Time.frameCount; _lockCached = Cursor.lockState == CursorLockMode.Locked && BlockovPointer_IsLocked() != 0; }
                return _lockCached;
            }
        }
        static void RequestLock()
        {
            Cursor.lockState = CursorLockMode.Locked;
            BlockovPointer_RequestOnNextInput();      // Unity가 이미 Locked라고 알고 있으면 스스로 다시 요청하지 않으므로 직접
        }
#else
        public static bool PointerLocked => Cursor.lockState == CursorLockMode.Locked;
        static void RequestLock() => Cursor.lockState = CursorLockMode.Locked;
#endif
        /// <summary>지금 마우스를 잠그고 싶은 상태 (게임 중, 지도·사망·결과·상자 창·글자 입력·비행기가 아님). 잠겨 있지 않으면 "클릭하여 계속"</summary>
        public static bool WantLock { get; private set; }
        [Tooltip("쿼터뷰 Z/C 회전 (도/초)")]
        public float KeyRotateSpeed = 90f;
        // 호환용 (쓰지 않음)
        public static bool Ads, AdsSniper;
        /// <summary>v17 슬라이딩 중 (game-spec 30장): E 설정과 관계없이 숄더뷰. 쿼터뷰에서 들어가면 진행 방향(SlideYaw) 뒤에서 시작하고,
        /// 그 뒤로는 마우스로 자유롭게 둘러본다 (진행 방향은 A/D로만 바뀐다). 카메라는 어깨 옆이 아니라 캐릭터 바로 뒤·조금 멀리. 조준경은 쓰지 않는다</summary>
        public static bool ForceShoulder;
        public static float SlideYaw;
        const float SlideCamExtraDist = 1.5f;   // 슬라이딩 중 카메라를 더 뒤로 (m)
        float _slideCamW;                       // 0 = 숄더뷰 자리, 1 = 슬라이딩 둘러보기 자리 (0.3초에 걸쳐 바뀜)
        // v19 속도감 (game-spec 32장): 빠를수록 시야각이 넓어지고 카메라가 조금 더 물러나며 살짝 떨린다
        /// <summary>슬라이딩 연출 세기 0~1: SlideFxFrom(14 m/s)에서 0, SlideFxFull(16 m/s)에서 1 (LocalPlayerController가 매 프레임 넣음)</summary>
        public static float SlideSpeed01;
        const float SlideFovAdd = 20f, SlideFastExtraDist = 1.2f, SlideShake = 0.05f;
        float _slideFast;                       // SlideSpeed01을 부드럽게 따라간 값
        float SideNow => ShoulderSide * (1f - _slideCamW);
        float DistNow => ShoulderDistance + (SlideCamExtraDist + SlideFastExtraDist * _slideFast) * _slideCamW;

        /// <summary>플레이 시작마다 (에디터 도메인 리로드 꺼짐 → 정적 값이 이전 플레이에서 남는다, PlaySessionReset)</summary>
        internal static void ResetStatics()
        {
            Shoulder = false; Scope = false; Rotating = false; WantLock = false; Transitioning = false;
            ForceShoulder = false; SlideYaw = 0f; SlideSpeed01 = 0f;
            Yaw = 0f; ViewPitch = 3f; QuarterYaw = 0f;
        }
        // ---- 숄더뷰 ↔ 쿼터뷰 전환 연출 (2026-12-10) ----
        /// <summary>전환 연출 중 (조준 방향은 고정한다, LocalPlayerController)</summary>
        public static bool Transitioning { get; private set; }
        [Tooltip("숄더뷰 ↔ 쿼터뷰 전환 시간 (초)")]
        public float TransitionSeconds = 0.3f;      // 2026-12-11: 영상 — 0.1초에 대부분, 0.3초에 자리 잡음
        // 2026-12-11 (케로로팡팡 영상): 전환은 캐릭터를 중심으로 도는 궤도 보간 — 피벗·방향·피치·거리(로그)·옆 이동·시야각을 섞는다.
        // 직선 보간과 달리 캐릭터가 화면에서 벗어나지 않고, 숄더뷰 → 쿼터뷰는 처음 0.1초에 위·뒤로 크게 빠졌다가 천천히 자리 잡는다 (4차 ease-out)
        struct CamPose { public Vector3 Pivot; public float Yaw, Pitch, Dist, Side, Fov; }
        CamPose _tFrom, _tLast;
        float _tStart = -1f;

        /// <summary>지금 시점(Shoulder 플래그 기준)의 궤도 자리 (숄더뷰 스프링 암은 제외)</summary>
        CamPose ModePose()
        {
            if (Shoulder && Target != null)
            {
                if (Scope) return new CamPose { Pivot = Target.position + Vector3.up * 1.6f, Yaw = Yaw, Pitch = ViewPitch, Dist = -0.55f, Side = 0f, Fov = _fov };
                return new CamPose { Pivot = Target.position + Vector3.up * ShoulderHeight, Yaw = Yaw, Pitch = ViewPitch, Dist = DistNow, Side = SideNow, Fov = _fov };
            }
            return new CamPose { Pivot = _focus + Vector3.up * QuarterLookHeight, Yaw = QuarterYaw, Pitch = Pitch, Dist = Distance, Side = 0f, Fov = QuarterFov };
        }

        static CamPose Blend(CamPose a, CamPose b, float s)
        {
            float dist = a.Dist > 0.2f && b.Dist > 0.2f
                ? Mathf.Exp(Mathf.Lerp(Mathf.Log(a.Dist), Mathf.Log(b.Dist), s))       // 거리는 로그로 (2.5m ↔ 55m가 고르게)
                : Mathf.Lerp(a.Dist, b.Dist, s);
            return new CamPose
            {
                Pivot = Vector3.Lerp(a.Pivot, b.Pivot, s),
                Yaw = Mathf.LerpAngle(a.Yaw, b.Yaw, s),
                Pitch = Mathf.Lerp(a.Pitch, b.Pitch, s),
                Dist = dist,
                Side = Mathf.Lerp(a.Side, b.Side, s),
                Fov = Mathf.Lerp(a.Fov, b.Fov, s),
            };
        }

        void Place(CamPose p)
        {
            var rot = Quaternion.Euler(p.Pitch, p.Yaw, 0f);
            var pos = p.Pivot + rot * new Vector3(p.Side, 0f, -p.Dist);
            float fl = ObstacleMap.FloorAt(Mathf.FloorToInt(pos.x), Mathf.FloorToInt(pos.z)) + CamFloorClearance;
            if (pos.y < fl) pos.y = fl;     // 전환 중에도 바닥 아래로 내려가지 않게
            transform.SetPositionAndRotation(pos, rot);
            _cam.fieldOfView = p.Fov;
        }

        /// <summary>전환 시작: 보이던 자리(전환 중이면 그 중간 자리)에서 출발한다. Enter/ExitShoulder 전에 부른다</summary>
        void BeginTransition()
        {
            _tFrom = Transitioning ? _tLast : ModePose();
            _tStart = Time.unscaledTime;
            Transitioning = true;
        }

        /// <summary>이번 프레임: 출발 자리 → 지금 시점의 궤도 자리로. 끝나면 각 시점의 평소 처리로 넘긴다</summary>
        void ApplyTransition()
        {
            if (!Transitioning) return;
            float t = TransitionSeconds > 0f ? (Time.unscaledTime - _tStart) / TransitionSeconds : 1f;
            if (t >= 1f || Target == null) { Transitioning = false; return; }
            float u = 1f - t;
            float s = 1f - u * u * u * u;
            _tLast = Blend(_tFrom, ModePose(), s);
            Place(_tLast);
            _cam.nearClipPlane = 0.1f;
            _cam.farClipPlane = Distance + FogEnd + 20f;
            // 2026-12-12: 전환 중에도 안개를 끄지 않고 지금 거리·피치로 맞춘다 (예전엔 꺼서 0.3초 동안 먼 곳이 깜빡였다)
            SetFogFor(Mathf.Max(0f, _tLast.Dist), _tLast.Pitch);
        }

        /// <summary>선형 안개 (카메라 기준 거리). 처음 부를 때 씬 원래 값을 저장해 두고 OnDisable에서 되돌린다</summary>
        void SetFog(float start, float end)
        {
            if (!_fogSaved)
            {
                _fogSaved = true;
                _fogWas = RenderSettings.fog; _fogModeWas = RenderSettings.fogMode;
                _fogStartWas = RenderSettings.fogStartDistance; _fogEndWas = RenderSettings.fogEndDistance; _fogColorWas = RenderSettings.fogColor;
            }
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogStartDistance = start;
            RenderSettings.fogEndDistance = end;
            RenderSettings.fogColor = FogColor;
        }

        /// <summary>2026-12-12: 안개 색 = 배경색 #D9D9D9. skybox 대신 단색으로 지워 먼 곳이 배경에 그대로 녹아든다</summary>
        public static readonly Color FogColor = new Color(0xD9 / 255f, 0xD9 / 255f, 0xD9 / 255f, 1f);

        // 2026-12-12: 사용자 설정 (5 / 1.8 / 1.2)
        public float ShoulderDistance = 5f, ShoulderHeight = 1.8f, ShoulderSide = 1.2f;
        /// <summary>숄더뷰에 들어갈 때 위·아래 각도 (아래가 +)</summary>
        public const float ShoulderEnterPitch = 3f;
        /// <summary>카메라가 바닥(윗면)에서 떨어지는 최소 높이: 하늘을 볼 때 바닥에 가리지 않게 암을 줄인다</summary>
        const float CamFloorClearance = 0.3f;
        public float ShoulderFov = 60f, AdsFov = 35f, SniperFov = 20f;
        [Tooltip("숄더뷰 마우스 시점 (도 / 픽셀)")]
        public float MouseSensitivity = 0.12f;
        [Tooltip("쿼터뷰 오른쪽 버튼 끌기 회전 (도 / 픽셀)")]
        public float RotateSensitivity = 0.25f;
        /// <summary>
        /// 안개: 캐릭터 앞 수평 거리 기준 40m부터 짙어져 58m(= 다른 캐릭터를 숨기는 거리 GameController.CullHide)에서 다 가린다.
        /// 사거리 60m·서버 시야 보장 60m 안쪽이라 '흐릿하게라도 보이는 적은 맞는다'. 카메라 깊이 = 카메라 거리 + 앞 거리 × cos(피치)
        /// </summary>
        public const float FogStart = 40f, FogEnd = 58f;

        void SetFogFor(float camDist, float pitchDeg)
        {
            float c = Mathf.Cos(Mathf.Clamp(pitchDeg, -60f, 60f) * Mathf.Deg2Rad);
            SetFog(camDist + FogStart * c, camDist + FogEnd * c);
        }
        bool _fogSaved, _fogWas;
        FogMode _fogModeWas;
        float _fogStartWas, _fogEndWas;
        Color _fogColorWas;
        float _fov;

        /// <summary>숄더뷰 전환 가능 (터치·사망·맵 열림이 아니고 게임 중)</summary>
        static bool CanShoulder()
        {
            var gc = GameController.Instance;
            return !TouchControls.Active && GameSession.InGame && gc != null && !gc.LocalDead && !gc.ShowMinimap;
        }
        bool _wantShoulder;

        public void SetShoulder(bool on)
        {
            _wantShoulder = on;
            PlayerPrefs.SetInt(PrefKey, on ? 1 : 0);
        }

        /// <summary>조준경 무기 = 저격총 (2026-12-12: 사거리가 모두 60m라 사거리로 고르지 않고 무기 id로)</summary>
        public const byte SniperClass = 3;     // v17 무기군
        public static bool IsScopeWeapon(WeaponDef w) => w != null && w.Cls == SniperClass;

        void Awake()
        {
            _cam = GetComponent<Camera>();
            _cam.clearFlags = CameraClearFlags.SolidColor;     // 안개와 같은 단색 배경 (skybox 쓰지 않음)
            _cam.backgroundColor = FogColor;
            _cam.orthographic = false;
            _cam.nearClipPlane = 0.3f;
            _cam.farClipPlane = Distance + FogEnd + 20f;
            _cam.fieldOfView = QuarterFov;
            _wantShoulder = PlayerPrefs.GetInt(PrefKey, 0) == 1;
            _fov = ShoulderFov;
        }

        void OnDisable()
        {
            if (Shoulder) ExitShoulder();
            Scope = false;
            Transitioning = false;
            if (_fogSaved)
            {
                RenderSettings.fog = _fogWas; RenderSettings.fogMode = _fogModeWas;
                RenderSettings.fogStartDistance = _fogStartWas; RenderSettings.fogEndDistance = _fogEndWas; RenderSettings.fogColor = _fogColorWas;
                _fogSaved = false;
            }
        }

        public void SnapTo(Vector3 p)
        {
            _focus = p;
            Apply();
        }

        void LateUpdate()
        {
#if ENABLE_INPUT_SYSTEM
            var kbv = UnityEngine.InputSystem.Keyboard.current;
            if (kbv != null && kbv.eKey.wasPressedThisFrame && !TouchControls.Active && GameSession.InGame && !WebTextInputFocused())
            {
                SetShoulder(!_wantShoulder);
                // 2026-12-12: 쿼터뷰 → 숄더뷰는 지금 화면 방향 그대로 (에임 방향으로 화면을 돌리지 않는다). 조준점은 화면 가운데
                if (_wantShoulder && !Shoulder) { Yaw = QuarterYaw; ViewPitch = ShoulderEnterPitch; }
            }
#endif
            UpdatePointerLock();
            bool shoulder = (_wantShoulder || ForceShoulder) && CanShoulder() && Target != null;
            if (shoulder && !Shoulder)
            {
                // v17: 슬라이딩으로 들어가면 진행 방향 뒤에서 본다
                if (ForceShoulder && !_wantShoulder) { Yaw = SlideYaw; ViewPitch = ShoulderEnterPitch; }
                BeginTransition(); EnterShoulder();
            }
            else if (!shoulder && Shoulder) { BeginTransition(); ExitShoulder(); }
            Scope = Shoulder && !ForceShoulder && IsScopeWeapon(GameSession.MyWeapon);
            _slideCamW = Mathf.MoveTowards(_slideCamW, ForceShoulder && Shoulder ? 1f : 0f, Time.unscaledDeltaTime / 0.3f);
            _slideFast = Mathf.Lerp(_slideFast, SlideSpeed01, 1f - Mathf.Exp(-6f * Time.unscaledDeltaTime));
            if (Shoulder) { UpdateLook(); UpdateShoulder(); ApplyTransition(); return; }
            UpdateRotateInput();
#if ENABLE_INPUT_SYSTEM
            // 줌: [ 줌인 / ] 줌아웃, 누르는 동안 연속 (game-spec 3.5). 마우스 휠은 전체 맵 줌 전용
            var kb = UnityEngine.InputSystem.Keyboard.current;
            // v10.2: Alt+[ 줌인 / Alt+] 줌아웃 (디버그, 화면 안내 없음)
            if (kb != null && (kb.leftAltKey.isPressed || kb.rightAltKey.isPressed))
            {
                float dir = (kb.rightBracketKey.isPressed ? 1f : 0f) - (kb.leftBracketKey.isPressed ? 1f : 0f);
                if (dir != 0f)
                    Zoom = Mathf.Clamp(Zoom * Mathf.Exp(dir * ZoomSpeed * Time.unscaledDeltaTime), MinZoom, CameraViewHalfExtent);
                // Alt+- / Alt+= : 가상 커서 감도 (PlayerPrefs 저장)
                float sd = (kb.equalsKey.wasPressedThisFrame ? 0.1f : 0f) - (kb.minusKey.wasPressedThisFrame ? 0.1f : 0f);
                if (sd != 0f)
                {
                    VirtualCursor.Sensitivity = Mathf.Round((VirtualCursor.Sensitivity + sd) * 10f) / 10f;
                    var gcs = GameController.Instance;
                    if (gcs != null) gcs.Feed.Add(new GameController.KillFeed { Text = $"<color=#aaaaaa>커서 감도 {VirtualCursor.Sensitivity:0.0}</color>", Time = Time.time });
                }
            }
#endif
            if (Target != null)
                _focus = Vector3.Lerp(_focus, Target.position, 1f - Mathf.Exp(-FollowSharpness * Time.deltaTime));
            Apply();
            ApplyTransition();
        }

        void Apply()
        {
            float dist = Distance;
            _cam.orthographic = false;
            _cam.fieldOfView = QuarterFov;
            _cam.nearClipPlane = 0.3f;
            _cam.farClipPlane = dist + FogEnd + 20f;
            var rot = Quaternion.Euler(Pitch, QuarterYaw, 0);      // v13: 오른쪽 버튼으로 돌린 방향
            transform.rotation = rot;
            transform.position = _focus + Vector3.up * QuarterLookHeight - rot * Vector3.forward * dist;
            SetFogFor(dist, Pitch);
        }

        static bool WebTextInputFocused() => GUIUtility.keyboardControl != 0;

        /// <summary>숄더뷰·조준경 카메라 위치 (UpdateShoulder와 같은 식, 스프링 암 포함)</summary>
        Vector3 ShoulderCamPos(float yaw, float pitch, bool scope)
        {
            float yr = yaw * Mathf.Deg2Rad;
            if (scope) return Target.position + Vector3.up * 1.6f + new Vector3(Mathf.Sin(yr), 0, Mathf.Cos(yr)) * 0.55f;
            var rot = Quaternion.Euler(pitch, yaw, 0);
            Vector3 pivot = Target.position + Vector3.up * ShoulderHeight;
            Vector3 want = pivot + rot * new Vector3(SideNow, 0, -DistNow);
            // 스프링 암: 캐릭터 → 카메라 사이에 벽(총알이 막히는 칸)이 있으면 그 앞으로 당긴다 (여유 0.3m)
            Vector2 a = new Vector2(pivot.x, pivot.z), b = new Vector2(want.x, want.z);
            float t = ObstacleMap.RaycastBullet(a, b);
            if (t <= 1f)
            {
                float len = Vector2.Distance(a, b);
                float k = len > 0.01f ? Mathf.Max(0f, t * len - 0.3f) / len : 0f;
                want = Vector3.Lerp(pivot, want, k);
            }
            // 2026-12-12: 하늘을 보면(피치 위) 카메라가 바닥 아래로 내려가 바닥에 가린다 → 암을 줄여 바닥(윗면) + 0.3m 위에 둔다
            for (int i = 0; i < 3; i++)
            {
                float fl = ObstacleMap.FloorAt(Mathf.FloorToInt(want.x), Mathf.FloorToInt(want.z)) + CamFloorClearance;
                if (want.y >= fl) break;
                float drop = pivot.y - want.y;
                float k = drop > 0.01f ? Mathf.Clamp01((pivot.y - fl) / drop) : 0f;
                want = Vector3.Lerp(pivot, want, k);
                if (i == 2 && want.y < fl) want.y = fl;
            }
            return want;
        }

        void EnterShoulder()
        {
            Shoulder = true;
            _cam.orthographic = false;
            _cam.nearClipPlane = 0.1f;
            _cam.farClipPlane = FogEnd + ShoulderDistance + 12f;
            _fov = ShoulderFov;
            _cam.fieldOfView = _fov;
            SetFogFor(Scope ? 0f : ShoulderDistance, ViewPitch);
            // FPS처럼 마우스를 잠근다 (WebGL은 E 키·클릭 같은 사용자 입력 안에서 잠긴다)
            RequestLock();
        }

        void ExitShoulder()
        {
            // 숄더뷰 화면 가운데 레이가 닿은 지점 (원근 카메라가 아직 숄더뷰 상태일 때)
            bool hadTarget = Target != null;
            Shoulder = false;
            Scope = false;
            // 2026-12-11 (영상): 쿼터뷰로 돌아와도 바라보던 방향 그대로 (카메라가 옆으로 돌지 않고 위·뒤로 빠진다)
            if (hadTarget) QuarterYaw = Yaw;
            // 잠금은 그대로 둔다 (쿼터뷰도 잠금 + 가상 커서). 풀어야 하는 상태면 UpdatePointerLock이 푼다
            if (Target != null)
            {
                SnapTo(Target.position);
                // 2026-12-10: 숄더뷰 조준점이 화면 가운데였으므로 쿼터뷰로 돌아와도 가상 커서는 화면 가운데에서 시작한다.
                // (캐릭터 조준 방향은 마우스를 움직일 때까지 숄더뷰 방향 그대로)
                if (hadTarget) VirtualCursor.SetPosition(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
            }
        }

        /// <summary>마우스 잠금을 풀어야 하는 상태가 아닌가 (게임 화면에서 조준 중)</summary>
        static bool ComputeWantLock()
        {
            var gc = GameController.Instance;
            if (TouchControls.Active || !GameSession.InGame || gc == null || gc.Disconnected) return false;
            if (gc.LocalDead || gc.ShowMinimap || gc.ShowInventory || GameHUD.LootVisible || WebTextInputFocused() || WebTextInput.IsOpen) return false;
            if (gc.Br != null && (BrSession.InPlane || (BrSession.HasResult && BrSession.ResultPanelOpen))) return false;
            return true;
        }

        /// <summary>
        /// 잠금 정책: 풀어야 하는 상태면 풀고, 잠그고 싶은데 풀려 있으면(처음·Esc·창을 닫은 뒤) UI 밖 클릭에서 다시 잠근다.
        /// WebGL은 클릭·키 입력 안에서만 잠기고, 풀린 직후 약 1초는 브라우저가 거부한다 → 실패해도 다음 클릭에서 다시 시도
        /// </summary>
        void UpdatePointerLock()
        {
            WantLock = ComputeWantLock();
            if (!WantLock)
            {
                if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
                return;
            }
            if (PointerLocked) return;
#if ENABLE_INPUT_SYSTEM
            var mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse == null) return;
            if (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame)
            {
                var mp = VirtualCursor.Position;
                if (!GameHUD.IsPointerOverUi(mp) && !PartyManager.IsPointerOverUi(mp)) RequestLock();
            }
#endif
        }

        /// <summary>숄더뷰·조준경: 조준점은 화면 가운데 고정, 마우스 움직임으로 시점 (FPS). 잠금이 풀리면(Esc) 화면 클릭으로 다시 잠근다</summary>
        void UpdateLook()
        {
            Rotating = false;
#if ENABLE_INPUT_SYSTEM
            var mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse == null || !PointerLocked) return;      // 다시 잠그기는 UpdatePointerLock
            var d = mouse.delta.ReadValue();
            float sens = MouseSensitivity * Mathf.Min(1f, _fov / ShoulderFov);      // 조준경은 시야각에 비례해 느리게
            Yaw = Mathf.Repeat(Yaw + d.x * sens, 360f);
            ViewPitch = Mathf.Clamp(ViewPitch - d.y * sens, -35f, 35f);
#endif
        }

        /// <summary>쿼터뷰: 마우스 오른쪽 버튼을 누른 채 끌면 시점 회전 (케로로팡팡). UI·전체 맵 위에서 누른 것은 무시</summary>
        void UpdateRotateInput()
        {
#if ENABLE_INPUT_SYSTEM
            var mouse = UnityEngine.InputSystem.Mouse.current;
            var gc = GameController.Instance;
            if (mouse == null || TouchControls.Active || !GameSession.InGame || Target == null || (gc != null && gc.ShowMinimap)) { Rotating = false; return; }
            // 보조 회전 키 Z(왼쪽) / C(오른쪽): 마우스 제스처(웨일 등)와 겹칠 때
            var kbr = UnityEngine.InputSystem.Keyboard.current;
            if (kbr != null && !WebTextInputFocused() && !WebTextInput.IsOpen)
            {
                float kdir = (kbr.cKey.isPressed ? 1f : 0f) - (kbr.zKey.isPressed ? 1f : 0f);     // 2026-12-12: Q는 무기 교체 → Z 왼쪽 / C 오른쪽
                if (kdir != 0f) QuarterYaw = Mathf.Repeat(QuarterYaw + kdir * KeyRotateSpeed * Time.unscaledDeltaTime, 360f);
            }
            if (mouse.rightButton.wasPressedThisFrame)
            {
                var mp = VirtualCursor.Position;
                Rotating = !GameHUD.IsPointerOverUi(mp) && !PartyManager.IsPointerOverUi(mp);
            }
            if (!mouse.rightButton.isPressed) Rotating = false;
            if (!Rotating) return;
            var d = mouse.delta.ReadValue();
            QuarterYaw = Mathf.Repeat(QuarterYaw + d.x * RotateSensitivity, 360f);
#else
            Rotating = false;
#endif
        }

        void UpdateShoulder()
        {
            float targetFov = Scope ? SniperFov : ShoulderFov + SlideFovAdd * _slideFast * _slideCamW;
            _fov = Mathf.Lerp(_fov, targetFov, 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime));
            _cam.fieldOfView = _fov;
            _cam.nearClipPlane = 0.1f;
            _cam.farClipPlane = FogEnd + ShoulderDistance + 12f;
            SetFogFor(Scope ? 0f : ShoulderDistance, ViewPitch);

            // 1인칭 조준경: 눈 높이(1.6m)·몸 앞 0.55m, 숄더뷰: 오른쪽 어깨 뒤 + 스프링 암 (ShoulderCamPos)
            transform.SetPositionAndRotation(ShoulderCamPos(Yaw, ViewPitch, Scope), Quaternion.Euler(ViewPitch, Yaw, 0));
            // v19: 빠르게 미끄러질 때만 아주 작게 떨린다 (최대 5cm)
            float shake = SlideShake * _slideFast * _slideFast * _slideCamW;
            if (shake > 0.001f)
            {
                float ts = Time.time * 18f;
                transform.position += transform.right * ((Mathf.PerlinNoise(ts, 0.3f) - 0.5f) * 2f * shake) + transform.up * (Mathf.PerlinNoise(0.7f, ts) * shake);
            }
            _focus = Target.position;
        }

        /// <summary>
        /// 숄더뷰 조준점 (game-spec 24.1): screenPos를 지나는 카메라 레이를 0.25m 간격으로 따라가며
        /// 처음 닿는 곳(바닥·윗면, 벽·멀쩡한 파괴 가능 엄폐물(높이 3m까지), 적 캐릭터 몸통)을 돌려준다. 없으면 레이 위 45m.
        /// </summary>
        public bool ShoulderAimPoint(Vector2 screenPos, out Vector3 point) => ScreenAimPoint(screenPos, out point);

        /// <summary>
        /// 숄더뷰 화면 가운데 레이 (지금 Yaw·ViewPitch로 자리 잡은 카메라 기준). 전환 연출 중에도 도착할 시점의 레이라서
        /// E를 누르자마자 쏴도 조준 방향·탄 기울기가 숄더뷰 조준점을 따른다 (2026-12-12)
        /// </summary>
        public bool ShoulderCenterAimPoint(out Vector3 point)
        {
            if (Target == null) return ScreenAimPoint(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f), out point);
            bool scope = IsScopeWeapon(GameSession.MyWeapon);
            var rot = Quaternion.Euler(ViewPitch, Yaw, 0f);
            return RayAimPoint(new Ray(ShoulderCamPos(Yaw, ViewPitch, scope), rot * Vector3.forward), out point);
        }

        /// <summary>
        /// 화면 레이캐스트 (숄더뷰·쿼터뷰 공통): screenPos 레이가 처음 닿는 바닥·윗면·벽(3m까지)·적 몸통.
        /// 쿼터뷰(정사영)는 높이 4m 평면 ~ 지면 사이만 0.25m 간격으로 보고, 닿는 게 없으면 지면 점(true).
        /// 숄더뷰는 카메라 앞 1~60m, 없으면 레이 위 45m(false)
        /// </summary>
        public bool ScreenAimPoint(Vector2 screenPos, out Vector3 point) => RayAimPoint(_cam.ScreenPointToRay(screenPos), out point);

        bool RayAimPoint(Ray ray, out Vector3 point)
        {
            var gc = GameController.Instance;
            const float step = 0.25f;
            float t0 = 1f, t1 = 60f;
            // 아래를 향하는 레이(쿼터뷰·숄더뷰 아래쪽): 높이 4m ~ 지면 사이만 본다. 위를 향하면 카메라 앞 1~60m
            bool down = ray.direction.y < -1e-4f;
            if (down)
            {
                t0 = Mathf.Max(1f, (ObstacleMap.BlockingWallMinHeight + 2f - ray.origin.y) / ray.direction.y);
                t1 = Mathf.Min(t0 + 200f, (0f - ray.origin.y) / ray.direction.y);
            }
            Vector3 self = Target != null ? Target.position : Vector3.zero;
            for (float d = t0; d <= t1; d += step)
            {
                var q = ray.GetPoint(d);
                if ((new Vector2(q.x - self.x, q.z - self.z)).sqrMagnitude < 0.36f) continue;    // 내 몸
                int cx = Mathf.FloorToInt(q.x), cz = Mathf.FloorToInt(q.z);
                if (q.y <= ObstacleMap.FloorAt(cx, cz)) { point = q; return true; }
                if (q.y < ObstacleMap.BlockingWallMinHeight + 1f && ObstacleMap.RaycastBullet(new Vector2(q.x, q.z), new Vector2(q.x, q.z)) <= 1f) { point = q; return true; }
                if (gc != null)
                    foreach (var rc in gc.RemoteCharacters)
                    {
                        if (rc == null || rc.IsDying) continue;
                        var p = rc.transform.position;
                        float dx = q.x - p.x, dz = q.z - p.z;
                        if (dx * dx + dz * dz < 0.36f && q.y >= p.y && q.y <= p.y + 2f) { point = q; return true; }
                    }
                if (GameSession.Practice && PracticeRange.Instance != null)     // 연습장 과녁
                    foreach (var t in PracticeRange.Instance.Targets)
                    {
                        float dx = q.x - t.Pos.x, dz = q.z - t.Pos.y;
                        if (dx * dx + dz * dz < 0.36f && q.y >= t.BaseY && q.y <= t.BaseY + 2f) { point = q; return true; }
                    }
            }
            if (down) { point = ray.GetPoint(t1); point.y = Mathf.Max(0f, point.y); return true; }
            point = ray.GetPoint(45f);
            return false;
        }

        /// <summary>v10.2 Alt+P: 카메라 기본값 (줌 20, 바로 대상 위치로)</summary>
        public const float DefaultZoom = 10f;
        public void ResetView()
        {
            Zoom = DefaultZoom;
            if (Target != null) SnapTo(Target.position);
        }

        /// <summary>마우스 위치의 지면(y=0) 좌표</summary>
        public bool MouseGround(Vector2 screenPos, out Vector3 point)
        {
            var ray = _cam.ScreenPointToRay(screenPos);
            var plane = new Plane(Vector3.up, Vector3.zero);
            if (plane.Raycast(ray, out float d))
            {
                point = ray.GetPoint(d);
                return true;
            }
            point = Vector3.zero;
            return false;
        }
    }
}
