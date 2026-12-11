using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// IMGUI 공통 스타일/폰트. 한글 표시를 위해 Resources/Fonts/NotoSansKR-Subset(한글 음절·자모·ASCII 부분집합)을 사용한다.
    /// (WebGL은 OS 폰트 대체가 없어 한글 폰트를 반드시 포함해야 한다)
    /// </summary>
    public static class UiKit
    {
        static Font _font;
        static Texture2D _white;
        static GUIStyle _label, _labelCenter, _labelRight, _title, _button, _field, _box;
        static int _styleScaleKey = -1;

        public static Font Font
        {
            get
            {
                if (_font == null) _font = Resources.Load<Font>("Fonts/NotoSansKR-Subset");
                return _font;
            }
        }

        public static Texture2D White
        {
            get
            {
                if (_white == null)
                {
                    _white = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    _white.SetPixel(0, 0, Color.white);
                    _white.Apply();
                }
                return _white;
            }
        }

        /// <summary>해상도 기준 UI 배율 (세로 1080 = 1.0)</summary>
        public static float Scale => Mathf.Clamp(Screen.height / 1080f, 0.6f, 2f);

        public static int Px(float v) => Mathf.RoundToInt(v * Scale);

        /// <summary>OnGUI 시작 시 호출</summary>
        public static void Begin()
        {
            if (Font != null) GUI.skin.font = Font;
            int key = Mathf.RoundToInt(Scale * 100);
            if (key == _styleScaleKey && _label != null) return;
            _styleScaleKey = key;

            // 한글 폰트 줄 높이(글자 크기 x 약 1.45)가 라벨 사각형보다 커도 잘리지 않게 (game-spec 12.2)
            _label = new GUIStyle(GUI.skin.label) { font = Font, fontSize = Px(20), richText = true, wordWrap = false, clipping = TextClipping.Overflow, padding = new RectOffset(2, 2, 0, 0) };
            _label.normal.textColor = Color.white;
            _labelCenter = new GUIStyle(_label) { alignment = TextAnchor.MiddleCenter };
            _labelRight = new GUIStyle(_label) { alignment = TextAnchor.MiddleRight };
            _title = new GUIStyle(_labelCenter) { fontSize = Px(56), fontStyle = FontStyle.Bold };
            _button = new GUIStyle(GUI.skin.button) { font = Font, fontSize = Px(24), clipping = TextClipping.Overflow };
            _field = new GUIStyle(GUI.skin.textField) { font = Font, fontSize = Px(24), alignment = TextAnchor.MiddleLeft, padding = new RectOffset(Px(10), Px(10), 0, 0) };
            _box = new GUIStyle(GUI.skin.box);
        }

        public static GUIStyle Label => _label;
        public static GUIStyle LabelCenter => _labelCenter;
        public static GUIStyle LabelRight => _labelRight;
        public static GUIStyle Title => _title;
        public static GUIStyle Button => _button;
        public static GUIStyle Field => _field;

        public static GUIStyle Sized(GUIStyle baseStyle, float size, TextAnchor? anchor = null)
        {
            var s = new GUIStyle(baseStyle) { fontSize = Px(size) };
            if (anchor.HasValue) s.alignment = anchor.Value;
            return s;
        }

        public static void Rect(Rect r, Color c)
        {
            var old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, White);
            GUI.color = old;
        }

        public static void Panel(Rect r, float alpha = 0.55f) => Rect(r, new Color(0, 0, 0, alpha));

        /// <summary>그림자 있는 라벨</summary>
        public static void ShadowLabel(Rect r, string text, GUIStyle style, Color? color = null)
        {
            var old = style.normal.textColor;
            style.normal.textColor = new Color(0, 0, 0, 0.85f);
            GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), text, style);
            style.normal.textColor = color ?? old;
            GUI.Label(r, text, style);
            style.normal.textColor = old;
        }

        public static void Bar(Rect r, float t, Color fill, Color back)
        {
            Rect(r, back);
            Rect(new Rect(r.x, r.y, r.width * Mathf.Clamp01(t), r.height), fill);
        }

        ////////////////////////////////////////////////////////////////
        // 2026-12-12 카툰 HUD 스타일: 크림색 둥근 패널 + 진한 테두리 + 민트 게이지
        ////////////////////////////////////////////////////////////////
        public static readonly Color Cream = new Color(1f, 0.976f, 0.925f, 0.97f);
        public static readonly Color CreamDim = new Color(0.93f, 0.91f, 0.86f, 0.95f);
        public static readonly Color Ink = new Color(0.17f, 0.15f, 0.13f, 1f);
        public static readonly Color InkSoft = new Color(0.17f, 0.15f, 0.13f, 0.55f);
        public static readonly Color Mint = new Color(0.36f, 0.88f, 0.66f, 1f);
        public static readonly Color MintDark = new Color(0.18f, 0.62f, 0.47f, 1f);
        public static readonly Color Track = new Color(0.78f, 0.78f, 0.76f, 1f);
        public static readonly Color Gold = new Color(0.99f, 0.84f, 0.29f, 1f);
        public static readonly Color Danger = new Color(0.94f, 0.36f, 0.32f, 1f);

        static readonly System.Collections.Generic.Dictionary<int, GUIStyle> s_round = new System.Collections.Generic.Dictionary<int, GUIStyle>();

        /// <summary>반지름 r(화면 px)의 흰 둥근 사각형 9-slice 스타일 (안티에일리어싱)</summary>
        static GUIStyle RoundStyle(int r)
        {
            r = Mathf.Clamp(r, 1, 128);
            if (s_round.TryGetValue(r, out var st) && st.normal.background != null) return st;
            int n = r * 2 + 2;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float cx = Mathf.Clamp(x + 0.5f, r, n - r), cy = Mathf.Clamp(y + 0.5f, r, n - r);
                    float d = new Vector2(x + 0.5f - cx, y + 0.5f - cy).magnitude;
                    byte a = (byte)Mathf.RoundToInt(Mathf.Clamp01(r - d + 0.5f) * 255f);
                    px[y * n + x] = new Color32(255, 255, 255, a);
                }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            st = new GUIStyle { border = new RectOffset(r, r, r, r) };
            st.normal.background = tex;
            s_round[r] = st;
            return st;
        }

        /// <summary>둥근 사각형 채우기 (radius는 화면 px, 사각형 짧은 변의 절반까지)</summary>
        public static void Round(Rect rect, Color c, float radius)
        {
            if (Event.current.type != EventType.Repaint || rect.width <= 0 || rect.height <= 0) return;
            int r = Mathf.RoundToInt(Mathf.Min(radius, Mathf.Min(rect.width, rect.height) * 0.5f));
            if (r < 1) { Rect(rect, c); return; }
            var old = GUI.backgroundColor;
            GUI.backgroundColor = c;
            RoundStyle(r).Draw(rect, false, false, false, false);
            GUI.backgroundColor = old;
        }

        /// <summary>테두리 있는 둥근 패널</summary>
        public static void RoundPanel(Rect rect, Color fill, Color outline, float radius, float thickness)
        {
            Round(rect, outline, radius);
            Round(new Rect(rect.x + thickness, rect.y + thickness, rect.width - thickness * 2, rect.height - thickness * 2), fill, Mathf.Max(1f, radius - thickness));
        }

        /// <summary>카툰 기본 패널: 크림 바탕 + 진한 테두리 + 아래 그림자</summary>
        public static void Card(Rect rect, float radius = -1f, Color? fill = null, Color? outline = null, float thickness = -1f)
        {
            if (radius < 0) radius = Px(16);
            if (thickness < 0) thickness = Mathf.Max(2f, Px(2.5f));
            Round(new Rect(rect.x, rect.y + Px(3), rect.width, rect.height), new Color(0, 0, 0, 0.18f), radius);
            RoundPanel(rect, fill ?? Cream, outline ?? Ink, radius, thickness);
        }

        public static void Circle(Vector2 c, float radius, Color col) => Round(new Rect(c.x - radius, c.y - radius, radius * 2, radius * 2), col, radius);

        /// <summary>둥근 게이지 (트랙 + 채움)</summary>
        public static void PillBar(Rect r, float t, Color fill, Color track)
        {
            float rad = r.height * 0.5f;
            Round(r, track, rad);
            t = Mathf.Clamp01(t);
            if (t <= 0f) return;
            float w = Mathf.Max(r.height, r.width * t);
            Round(new Rect(r.x, r.y, w, r.height), fill, rad);
            // 윗부분 하이라이트
            Round(new Rect(r.x + rad * 0.6f, r.y + r.height * 0.18f, Mathf.Max(0, w - rad * 1.2f), r.height * 0.22f), new Color(1, 1, 1, 0.35f), r.height * 0.11f);
        }

        static readonly System.Collections.Generic.Dictionary<int, GUIStyle> s_ink = new System.Collections.Generic.Dictionary<int, GUIStyle>();

        /// <summary>진한 글씨(크림 패널 위) 스타일. key = 크기·정렬·굵기</summary>
        public static GUIStyle InkStyle(float size, TextAnchor anchor = TextAnchor.MiddleCenter, bool bold = true)
        {
            int px = Px(size);
            int key = px * 100 + (int)anchor * 2 + (bold ? 1 : 0);
            if (s_ink.TryGetValue(key, out var st) && st.font == Font) return st;
            st = new GUIStyle(GUI.skin.label) { font = Font, fontSize = px, alignment = anchor, richText = true, wordWrap = false, clipping = TextClipping.Overflow, padding = new RectOffset(0, 0, 0, 0), fontStyle = bold ? FontStyle.Bold : FontStyle.Normal };
            st.normal.textColor = Ink;
            s_ink[key] = st;
            return st;
        }

        /// <summary>테두리 글씨(지도·화면 위에 바로 쓰는 흰 글씨 + 진한 외곽)</summary>
        public static void OutlineLabel(Rect r, string text, GUIStyle style, Color color, Color? outline = null)
        {
            var old = style.normal.textColor;
            style.normal.textColor = outline ?? Ink;
            float o = Mathf.Max(1f, Px(1.5f));
            for (int i = 0; i < 8; i++)
            {
                float a = i * Mathf.PI / 4f;
                GUI.Label(new Rect(r.x + Mathf.Cos(a) * o, r.y + Mathf.Sin(a) * o, r.width, r.height), text, style);
            }
            style.normal.textColor = color;
            GUI.Label(r, text, style);
            style.normal.textColor = old;
        }
    }
}
