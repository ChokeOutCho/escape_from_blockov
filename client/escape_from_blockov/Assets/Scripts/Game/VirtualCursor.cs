using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 가상 커서 (game-spec 24.1, 2026-12-10): 쿼터뷰도 마우스를 잠그고(Pointer Lock) 커서는 게임이 직접 움직인다.
    ///  - 잠금 중(쿼터뷰): 매 프레임 Position += 마우스 이동량 × 감도, 화면 안으로 제한. 오른쪽 버튼을 누르고 있으면(시점 회전) 멈춘다.
    ///  - 잠금이 아닐 때: 실제 커서 위치를 그대로 따라간다 → 잠글 때 커서가 순간이동하지 않는다.
    ///  - 숄더뷰는 조준점이 화면 가운데라 이 값을 쓰지 않는다. 쿼터뷰로 돌아올 때 CameraRig가 조준 방향 지점에 놓는다(SetPosition).
    /// 좌표는 화면 좌표(아래가 0, Mouse.position과 같은 규칙). 프레임마다 처음 읽을 때 한 번 갱신된다.
    /// </summary>
    public static class VirtualCursor
    {
        public const string PrefSensitivity = "blockov.cursor.sens";
        public const float DefaultSensitivity = 1.0f;

        static Vector2 _pos;
        static int _frame = -1;
        static bool _wasLocked;
        static int _w, _h;
        static float _sens = -1f;
        static int _clickConsumedFrame = -1;

        internal static void ResetStatics() { _frame = -1; _clickConsumedFrame = -1; _wasLocked = false; _w = 0; _h = 0; _sens = -1f; }

        /// <summary>가상 커서 위치 (화면 좌표, 아래가 0)</summary>
        public static Vector2 Position { get { Tick(); return _pos; } }
        /// <summary>IMGUI 좌표 (위가 0)</summary>
        public static Vector2 GuiPosition { get { Tick(); return new Vector2(_pos.x, Screen.height - _pos.y); } }

        public static bool Locked => CameraRig.PointerLocked;     // 2026-12-17: Web은 브라우저의 실제 잠금

        public static float Sensitivity
        {
            get
            {
                if (_sens < 0f)
                {
                    try { _sens = PlayerPrefs.GetFloat(PrefSensitivity, DefaultSensitivity); } catch { _sens = DefaultSensitivity; }
                    _sens = Mathf.Clamp(_sens, 0.2f, 4f);
                }
                return _sens;
            }
            set
            {
                _sens = Mathf.Clamp(value, 0.2f, 4f);
                try { PlayerPrefs.SetFloat(PrefSensitivity, _sens); PlayerPrefs.Save(); } catch { }
            }
        }

        /// <summary>커서를 옮긴다 (잠금 중에만 의미가 있다. 아니면 다음 프레임에 실제 커서 위치로 돌아간다)</summary>
        public static void SetPosition(Vector2 screenPos)
        {
            Tick();
            _pos = Clamp(screenPos);
        }

        static Vector2 Clamp(Vector2 p) => new Vector2(Mathf.Clamp(p.x, 0f, Mathf.Max(0, Screen.width - 1)), Mathf.Clamp(p.y, 0f, Mathf.Max(0, Screen.height - 1)));

        static void Tick()
        {
            if (_frame == Time.frameCount) return;
            _frame = Time.frameCount;
            // 화면 크기가 바뀌면(전체화면 전환) 비율을 유지
            if (_w > 0 && _h > 0 && (_w != Screen.width || _h != Screen.height))
                _pos = new Vector2(_pos.x * Screen.width / _w, _pos.y * Screen.height / _h);
            _w = Screen.width; _h = Screen.height;
#if ENABLE_INPUT_SYSTEM
            var mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse == null) return;
            bool locked = Locked;
            if (!locked)
            {
                _pos = mouse.position.ReadValue();
            }
            else if (_wasLocked && !CameraRig.Shoulder && !mouse.rightButton.isPressed)
            {
                _pos += mouse.delta.ReadValue() * Sensitivity;
            }
            _wasLocked = locked;
#endif
            _pos = Clamp(_pos);
        }

        /// <summary>
        /// 잠금 중 IMGUI 버튼 클릭 (잠금 중에는 IMGUI가 진짜 커서 위치를 모른다): 이번 프레임 왼쪽 클릭이 guiRect(위가 0) 안이면 true.
        /// Repaint 이벤트에서 프레임당 한 번만 판정하고, 한 번 쓰이면 다른 버튼에는 넘기지 않는다. 잠금이 아니면 항상 false (GUI.Button이 처리)
        /// </summary>
        public static bool Clicked(Rect guiRect)
        {
#if ENABLE_INPUT_SYSTEM
            if (!Locked || Event.current == null || Event.current.type != EventType.Repaint) return false;
            if (_clickConsumedFrame == Time.frameCount) return false;
            var mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse == null || !mouse.leftButton.wasPressedThisFrame) return false;
            if (!guiRect.Contains(GuiPosition)) return false;
            _clickConsumedFrame = Time.frameCount;
            return true;
#else
            return false;
#endif
        }
    }
}
