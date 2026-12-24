using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
#endif

namespace Blockov.Game
{
    /// <summary>
    /// v9 모바일 트윈 스틱 (game-spec 19.10). 터치 화면(모바일 브라우저, 또는 한 번이라도 터치한 기기)에서만 켜진다.
    ///  - 화면 왼쪽 절반: 누른 곳이 중심인 이동 스틱. 끝까지 밀면 달리기
    ///  - 화면 오른쪽 절반(버튼 밖): 누른 곳이 중심인 조준 스틱. 밀고 있는 동안 그 방향으로 사격
    ///  - 오른쪽 버튼: 구르기 · F(누르고 있기: 상자 열기·아군 살리기) · 1 · 2 · 3(붕대) · 지도
    /// LocalPlayerController·ContainerManager·GameController가 값을 읽는다. 그리기는 IMGUI.
    /// </summary>
    public sealed class TouchControls : MonoBehaviour
    {
        public static TouchControls Instance { get; private set; }
        public static bool Active => Instance != null && Instance._enabled;

        public Vector2 Move { get; private set; }       // -1~1
        public Vector2 Aim { get; private set; }        // 방향 (0 = 조준 안 함)
        public bool Fire { get; private set; }
        public bool Sprint { get; private set; }
        public bool InteractHeld { get; private set; }
        public bool InteractPressed { get; private set; }

        bool _roll, _map, _jump;
        int _slot;
        bool _enabled;

        enum Btn { None = -1, Roll, Interact, Slot1, Slot2, Slot3, Map, Jump, Count }
        static readonly string[] BtnLabel = { "구르기", "F", "1", "2", "3", "지도", "점프" };
        readonly Rect[] _btn = new Rect[(int)Btn.Count];
        readonly bool[] _btnHeld = new bool[(int)Btn.Count];

        int _moveTouch = -1, _aimTouch = -1;
        Vector2 _moveOrigin, _moveNow, _aimOrigin, _aimNow;     // IMGUI 좌표 (위가 0)
        readonly System.Collections.Generic.Dictionary<int, Btn> _btnTouch = new System.Collections.Generic.Dictionary<int, Btn>();

        float StickRadius => UiKit.Px(110);

        public bool ConsumeRoll() { bool v = _roll; _roll = false; return v; }
        public bool ConsumeJump() { bool v = _jump; _jump = false; return v; }      // v13 (24.2)
        public bool ConsumeMap() { bool v = _map; _map = false; return v; }
        public int ConsumeSlot() { int v = _slot; _slot = 0; return v; }

        void Awake()
        {
            Instance = this;
            _enabled = Application.isMobilePlatform;
        }

        void OnDestroy() { if (Instance == this) Instance = null; }

        /// <summary>화면 좌표(아래가 0)가 터치 버튼·스틱 위인가 (HUD 클릭과 겹치지 않게)</summary>
        public static bool IsPointerOverControls(Vector2 screenPos)
        {
            if (!Active) return false;
            var g = new Vector2(screenPos.x, Screen.height - screenPos.y);
            foreach (var r in Instance._btn) if (r.Contains(g)) return true;
            return false;
        }

        void LayoutButtons()
        {
            float b = UiKit.Px(84), g = UiKit.Px(14);
            float right = Screen.width - UiKit.Px(24), bottom = Screen.height - UiKit.Px(28);
            // 오른쪽 아래에서 위로 두 줄: [점프][구르기][F] / [1][2][3] / [지도]
            _btn[(int)Btn.Roll] = new Rect(right - b, bottom - b, b, b);
            _btn[(int)Btn.Interact] = new Rect(right - b * 2 - g, bottom - b, b, b);
            _btn[(int)Btn.Jump] = new Rect(right - b * 3 - g * 2, bottom - b, b, b);
            float sb = UiKit.Px(64);
            float sy = bottom - b - g - sb;
            _btn[(int)Btn.Slot3] = new Rect(right - sb, sy, sb, sb);
            _btn[(int)Btn.Slot2] = new Rect(right - sb * 2 - g, sy, sb, sb);
            _btn[(int)Btn.Slot1] = new Rect(right - sb * 3 - g * 2, sy, sb, sb);
            _btn[(int)Btn.Map] = new Rect(right - sb, UiKit.Px(150), sb, sb);
        }

        Btn HitButton(Vector2 gui)
        {
            for (int i = 0; i < _btn.Length; i++) if (_btn[i].Contains(gui)) return (Btn)i;
            return Btn.None;
        }

        void Update()
        {
            InteractPressed = false;
#if ENABLE_INPUT_SYSTEM
            var ts = Touchscreen.current;
            if (ts == null) { ResetSticks(); return; }
            LayoutButtons();
            bool any = false;
            var seen = new System.Collections.Generic.HashSet<int>();
            foreach (TouchControl t in ts.touches)
            {
                if (!t.press.isPressed) continue;
                any = true;
                int id = t.touchId.ReadValue();
                seen.Add(id);
                var p = t.position.ReadValue();
                var gui = new Vector2(p.x, Screen.height - p.y);
                if (id == _moveTouch) { _moveNow = gui; continue; }
                if (id == _aimTouch) { _aimNow = gui; continue; }
                if (_btnTouch.ContainsKey(id)) continue;
                // 새 터치: 버튼 → 왼쪽(이동) → 오른쪽(조준)
                var btn = HitButton(gui);
                if (btn != Btn.None) { _btnTouch[id] = btn; OnButtonDown(btn); continue; }
                if (GameController.Instance != null && GameController.Instance.ShowMinimap) continue;     // 지도·사망 화면은 IMGUI가 받는다
                if (gui.x < Screen.width * 0.5f && _moveTouch < 0) { _moveTouch = id; _moveOrigin = _moveNow = gui; }
                else if (gui.x >= Screen.width * 0.5f && _aimTouch < 0) { _aimTouch = id; _aimOrigin = _aimNow = gui; }
            }
            if (any) _enabled = true;
            if (_moveTouch >= 0 && !seen.Contains(_moveTouch)) _moveTouch = -1;
            if (_aimTouch >= 0 && !seen.Contains(_aimTouch)) _aimTouch = -1;
            var gone = new System.Collections.Generic.List<int>();
            foreach (var kv in _btnTouch) if (!seen.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (int id in gone) _btnTouch.Remove(id);
            for (int i = 0; i < _btnHeld.Length; i++) _btnHeld[i] = false;
            foreach (var kv in _btnTouch) _btnHeld[(int)kv.Value] = true;
#endif
            float R = StickRadius;
            if (_moveTouch >= 0)
            {
                var d = _moveNow - _moveOrigin;
                d.y = -d.y;                                     // 화면 위 = 월드 +Z
                float m = d.magnitude;
                Move = m > R ? d / m : d / R;
                Sprint = m > R * 0.92f;
            }
            else { Move = Vector2.zero; Sprint = false; }
            if (_aimTouch >= 0)
            {
                var d = _aimNow - _aimOrigin;
                d.y = -d.y;
                float m = d.magnitude;
                Aim = m > R * 0.15f ? d / m : Vector2.zero;
                Fire = m > R * 0.35f;
            }
            else { Aim = Vector2.zero; Fire = false; }
            InteractHeld = _btnHeld[(int)Btn.Interact];
        }

        void ResetSticks()
        {
            _moveTouch = _aimTouch = -1;
            Move = Aim = Vector2.zero;
            Fire = Sprint = InteractHeld = false;
            _btnTouch.Clear();
        }

        void OnButtonDown(Btn b)
        {
            switch (b)
            {
                case Btn.Roll: _roll = true; break;
                case Btn.Jump: _jump = true; break;
                case Btn.Interact: InteractPressed = true; break;
                case Btn.Slot1: _slot = 1; break;
                case Btn.Slot2: _slot = 6; break;     // v17: 총 돌려 들기 (Q와 같음)
                case Btn.Slot3: _slot = 3; break;
                case Btn.Map: _map = true; break;
            }
        }

        void OnGUI()
        {
            if (!_enabled) return;
            var gc = GameController.Instance;
            if (gc == null || gc.LocalView == null) return;
            GUI.depth = -10;
            UiKit.Begin();
            LayoutButtons();
            bool dead = gc.LocalDead;
            var lab = UiKit.Sized(UiKit.LabelCenter, 15);
            for (int i = 0; i < _btn.Length; i++)
            {
                var b = (Btn)i;
                if (dead && b != Btn.Map) continue;
                var r = _btn[i];
                bool held = _btnHeld[i];
                UiKit.Rect(r, new Color(0, 0, 0, held ? 0.55f : 0.32f));
                Outline(r, new Color(1, 1, 1, held ? 0.9f : 0.45f));
                string text = BtnLabel[i];
                if (b == Btn.Roll && gc.Local != null && !gc.Local.CanRoll) text = "<color=#888888>구르기</color>";
                if (b == Btn.Slot3) text = $"7\n<size={UiKit.Px(11)}>물고기 {GameSession.Bandages}</size>";
                if (b == Btn.Interact) text = $"F\n<size={UiKit.Px(11)}>열기·살리기</size>";
                UiKit.ShadowLabel(r, text, new GUIStyle(lab) { richText = true });
            }
            if (dead) return;
            float R = StickRadius;
            if (_moveTouch >= 0) DrawStick(_moveOrigin, _moveNow, R, new Color(0.6f, 0.85f, 1f));
            else DrawHint(new Vector2(Screen.width * 0.16f, Screen.height * 0.72f), R, "이동");
            if (_aimTouch >= 0) DrawStick(_aimOrigin, _aimNow, R, Fire ? new Color(1f, 0.55f, 0.4f) : new Color(1f, 0.9f, 0.6f));
            else DrawHint(new Vector2(Screen.width * 0.62f, Screen.height * 0.72f), R, "조준·사격");
        }

        static void Outline(Rect r, Color c)
        {
            UiKit.Rect(new Rect(r.x, r.y, r.width, 2), c);
            UiKit.Rect(new Rect(r.x, r.yMax - 2, r.width, 2), c);
            UiKit.Rect(new Rect(r.x, r.y, 2, r.height), c);
            UiKit.Rect(new Rect(r.xMax - 2, r.y, 2, r.height), c);
        }

        static void Circle(Vector2 c, float radius, Color col, int n = 32)
        {
            float dot = Mathf.Max(3f, radius * 0.06f);
            for (int i = 0; i < n; i++)
            {
                float a = i * Mathf.PI * 2f / n;
                UiKit.Rect(new Rect(c.x + Mathf.Cos(a) * radius - dot / 2, c.y + Mathf.Sin(a) * radius - dot / 2, dot, dot), col);
            }
        }

        static void DrawStick(Vector2 origin, Vector2 now, float R, Color col)
        {
            Circle(origin, R, new Color(col.r, col.g, col.b, 0.5f));
            var d = now - origin;
            if (d.magnitude > R) d = d.normalized * R;
            var k = origin + d;
            float s = R * 0.42f;
            UiKit.Rect(new Rect(k.x - s / 2, k.y - s / 2, s, s), new Color(col.r, col.g, col.b, 0.55f));
        }

        static void DrawHint(Vector2 c, float R, string text)
        {
            Circle(c, R * 0.8f, new Color(1, 1, 1, 0.12f), 24);
            UiKit.ShadowLabel(new Rect(c.x - R, c.y - UiKit.Px(12), R * 2, UiKit.Px(24)), text, UiKit.Sized(UiKit.LabelCenter, 14), new Color(1, 1, 1, 0.35f));
        }
    }
}
