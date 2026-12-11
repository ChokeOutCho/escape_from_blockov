using Blockov.Net;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 전투 HUD (IMGUI, game-spec 12.2, 12.3):
    ///  좌상단 RTT(LatencyHUD) + 킬 피드 / 우상단 TOP 3 / 상단 가운데 접속 인원·에어드랍 공지 / 좌하단 HP·점수·킬
    ///  하단 가운데 슬롯 바(1 특수 무기 · 2 권총 · 3 붕대)·붕대 게이지 / 우하단 조작법(키보드·마우스 그림, 누르는 동안 반투명)
    ///  F 상호작용 문구·원형 게이지, 루팅 창 / 캐릭터 머리 위 이름·HP / 히트 마커 / 전체 맵(M) / 사망 결과창
    ///  v9: 스태미나 원형 게이지, 피해 숫자, 빈사(빈사 체력·살리기 게이지), 점령 영역 안내, [부활 위치 지정] (19장)
    /// </summary>
    public sealed class GameHUD : MonoBehaviour
    {
        GameController _gc;

        // 마우스가 IMGUI 창 위에 있으면 사격하지 않는다 (LocalPlayerController가 조회)
        static Rect s_lootRect;
        static bool s_lootVisible;

        /// <summary>상자·에어드랍 창이 열려 있다 (마우스 잠금을 푼다)</summary>
        public static bool LootVisible => s_lootVisible;

        /// <summary>화면 좌표(아래가 0)가 클릭 가능한 HUD 창 위인가</summary>
        public static bool IsPointerOverUi(Vector2 screenPos)
        {
            if (!s_lootVisible) return false;
            return s_lootRect.Contains(new Vector2(screenPos.x, Screen.height - screenPos.y));
        }

        static GameHUD s_instance;
        void Awake() { _gc = GetComponent<GameController>(); s_instance = this; }

        /// <summary>화면 밖 지점 방향 세모 (v14 생존전 안전지대 등에서 사용)</summary>
        public static void DrawOffscreenArrow(Camera cam, Vector2 world, Color color, string label, Vector2 me)
        {
            if (s_instance == null || cam == null || (s_instance._gc != null && s_instance._gc.ShowMinimap)) return;
            if (s_triFill == null) { s_triFill = Triangle(true); s_triOutline = Triangle(false); }
            s_instance.ColoredArrow(cam, world, color, true, label, me);
        }

        void OnGUI()
        {
            if (_gc == null || _gc.LocalView == null) return;
            UiKit.Begin();
            var cam = _gc.Rig != null ? _gc.Rig.GetComponent<Camera>() : Camera.main;

            bool br = _gc.Br != null;                       // v14 생존전 방 (26장)
            bool practice = GameSession.Practice;           // 오프라인 연습장: 진영전·생존전 패널 없음
            bool inPlane = br && BrSession.InPlane;
            DrawCoverBars(cam);
            if (!inPlane) DrawNameplates(cam);
            DrawDamageNumbers(cam);
            DrawPopTexts(cam);
            DrawForecastLabels(cam);
            DrawAirdropArrows(cam);
            DrawKillFeed();
            DrawTopPills();
            DrawCompass(cam);
            if (!practice && !_gc.ShowMinimap && !_gc.LocalDead) DrawCornerMap(cam);
            else _cornerMapBottom = 0;
            if (!practice) DrawTop3();
            DrawHitMarker();
            if (!br && !practice) DrawWarBar();
            DrawAirdropNotice();
            if (!practice) DrawMapWarning();
            if (!_gc.LocalDead && !inPlane)
            {
                DrawWeaponCards();
                DrawHealthBar();
                DrawInteraction(cam);
                DrawRevivePrompt(cam);
                if (!br && !practice) DrawZonePrompt(cam);
                DrawLoot();
                if (_gc.LocalDowned) DrawDownedPanel();
            }
            else s_lootVisible = false;
            if (_gc.ShowMinimap && !practice) DrawMinimap(cam);
            if (_gc.Party != null) _gc.Party.OnHudGUI();
            if (_gc.LocalDead && !br && !practice) DrawRespawnPanel();
            if (br) _gc.Br.OnHudGUI(cam);
            else if (!practice) DrawWarResult();
            DrawCrosshair(cam);
            DrawLockPrompt();
        }

        /// <summary>마우스 잠금이 풀려 있는데 게임 화면이면(처음·Esc·창을 닫은 뒤) 가운데에 "클릭하여 계속" (2026-12-10)</summary>
        void DrawLockPrompt()
        {
            if (!CameraRig.WantLock || CameraRig.PointerLocked || TouchControls.Active || _gc.Disconnected) return;
            float w = UiKit.Px(520), h = UiKit.Px(64);
            var r = new Rect((Screen.width - w) / 2, Screen.height * 0.42f - h / 2, w, h);
            UiKit.Panel(r, 0.6f);
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(6), w, UiKit.Px(28)), "<b>화면을 클릭하면 계속합니다</b>", UiKit.Sized(UiKit.LabelCenter, 20));
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(34), w, UiKit.Px(22)), "<color=#aaaaaa>마우스가 화면 안에 잠깁니다 · Esc로 풀기</color>", UiKit.Sized(UiKit.LabelCenter, 14));
        }

        ////////////////////////////////////////////////////////////////
        // v10 십자선 (game-spec 20.10): 마우스 커서 대신. 적에게 올리면 0.6초 동안 좁혀지고, 쏠 때마다 벌어졌다 모인다(보이기만)
        ////////////////////////////////////////////////////////////////
        static float s_kick, s_kickAt, s_hoverStart = -1f;
        public static void CrosshairKick()
        {
            DecayKick();
            s_kick = Mathf.Min(s_kick + UiKit.Px(9), UiKit.Px(26));
        }
        static void DecayKick()
        {
            float dt = Time.unscaledTime - s_kickAt;
            s_kickAt = Time.unscaledTime;
            s_kick *= Mathf.Exp(-dt / 0.07f);
        }
        /// <summary>조준선 크기 배율 (2026-12-12: 30% 키움)</summary>
        public const float CrosshairScale = 1.3f;
        void DrawCrosshair(Camera cam)
        {
            var mouse = MouseScreen();
            // 숄더뷰 (24.1): 조준점 화면 가운데 고정. 저격총 조준경은 둘레를 어둡게
            if (CameraRig.Shoulder) mouse = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            if (CameraRig.Scope)
            {
                float rr = Screen.height * 0.46f, cx0 = Screen.width * 0.5f, cy0 = Screen.height * 0.5f;
                var dark = new Color(0, 0, 0, 0.82f);
                UiKit.Rect(new Rect(0, 0, cx0 - rr, Screen.height), dark);
                UiKit.Rect(new Rect(cx0 + rr, 0, Screen.width - cx0 - rr, Screen.height), dark);
                UiKit.Rect(new Rect(cx0 - rr, 0, rr * 2, cy0 - rr), dark);
                UiKit.Rect(new Rect(cx0 - rr, cy0 + rr, rr * 2, Screen.height - cy0 - rr), dark);
                UiKit.Rect(new Rect(cx0 - rr, cy0 - 0.5f, rr * 2, 1f), new Color(0, 0, 0, 0.7f));
                UiKit.Rect(new Rect(cx0 - 0.5f, cy0 - rr, 1f, rr * 2), new Color(0, 0, 0, 0.7f));
            }
            bool show = mouse != null && cam != null && !TouchControls.Active && !_gc.ShowMinimap && !_gc.LocalDead && !_gc.Disconnected
                        && WarSession.WarStateValue != 1 && !GameHUD.IsPointerOverUi(mouse.Value) && !PartyManager.IsPointerOverUi(mouse.Value);
            if (Event.current.type == EventType.Repaint) Cursor.visible = !show;
            if (!show)
            {
                s_hoverStart = -1f;
                // 잠금 중(쿼터뷰)에는 OS 커서가 안 보이므로 HUD 버튼 위 등에서는 화살표 가상 커서를 그린다
                if (mouse != null && CameraRig.PointerLocked && !CameraRig.Shoulder) DrawArrowCursor(new Vector2(mouse.Value.x, Screen.height - mouse.Value.y));
                return;
            }
            // 마우스가 보이는 적 위에 있나 (몸 중심과 화면 거리 40px)
            bool hover = false;
            float hr = UiKit.Px(40);
            foreach (var rc in _gc.RemoteCharacters)
            {
                if (rc == null || rc.IsDying || !rc.FogVisible || rc.IsAlly) continue;
                Vector3 b = cam.WorldToScreenPoint(rc.transform.position + Vector3.up * 1.0f);
                if (b.z >= 0 && (new Vector2(b.x, b.y) - mouse.Value).sqrMagnitude <= hr * hr) { hover = true; break; }
            }
            if (!hover && GameSession.Practice && PracticeRange.Instance != null)     // 연습장 과녁
                foreach (var t in PracticeRange.Instance.Targets)
                {
                    Vector3 b = cam.WorldToScreenPoint(new Vector3(t.Pos.x, t.BaseY + 1.0f, t.Pos.y));
                    if (b.z >= 0 && (new Vector2(b.x, b.y) - mouse.Value).sqrMagnitude <= hr * hr) { hover = true; break; }
                }
            if (hover && s_hoverStart < 0) s_hoverStart = Time.time;
            if (!hover) s_hoverStart = -1f;
            float k = hover ? Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((Time.time - s_hoverStart) / 0.6f)) : 0f;
            DecayKick();
            // 2026-12-11 (케로로팡팡): 흰 네 조각 원 + 끊긴 자리의 안쪽 눈금 + 가운데 작은 십자, 모두 검은 외곽선. 적(과녁) 위면 빨강으로 좁혀진다
            // 2026-12-12: 전체 크기 1.3배 (CrosshairScale)
            const float S = CrosshairScale;
            float ring = Mathf.Lerp(UiKit.Px(22 * S), UiKit.Px(15 * S), k) + s_kick;
            float tick = UiKit.Px(9 * S), th = Mathf.Max(2.5f * S, UiKit.Px(2.5f * S)), ol = Mathf.Max(1.5f, UiKit.Px(1.5f));
            var c = new Vector2(mouse.Value.x, Screen.height - mouse.Value.y);
            var col = hover ? new Color(1f, 0.25f, 0.22f) : Color.white;
            var outline = new Color(0f, 0f, 0f, 0.8f);
            var oldc = GUI.color;
            GUI.color = col;
            GUI.DrawTexture(new Rect(c.x - ring, c.y - ring, ring * 2f, ring * 2f), RingTexture);
            GUI.color = oldc;
            void Bar(Rect rr) { UiKit.Rect(new Rect(rr.x - ol, rr.y - ol, rr.width + ol * 2, rr.height + ol * 2), outline); UiKit.Rect(rr, col); }
            // 끊긴 자리(위·아래·왼쪽·오른쪽)에서 안쪽으로 눈금
            float r0 = ring * 0.98f;
            Bar(new Rect(c.x - th / 2, c.y - r0, th, tick));
            Bar(new Rect(c.x - th / 2, c.y + r0 - tick, th, tick));
            Bar(new Rect(c.x - r0, c.y - th / 2, tick, th));
            Bar(new Rect(c.x + r0 - tick, c.y - th / 2, tick, th));
            // 가운데 작은 십자
            float cs = UiKit.Px(5 * S), ct = Mathf.Max(2f * S, UiKit.Px(2f * S));
            UiKit.Rect(new Rect(c.x - cs - ol, c.y - ct / 2 - ol, cs * 2 + ol * 2, ct + ol * 2), outline);
            UiKit.Rect(new Rect(c.x - ct / 2 - ol, c.y - cs - ol, ct + ol * 2, cs * 2 + ol * 2), outline);
            UiKit.Rect(new Rect(c.x - cs, c.y - ct / 2, cs * 2, ct), col);
            UiKit.Rect(new Rect(c.x - ct / 2, c.y - cs, ct, cs * 2), col);
            // 2026-12-12 쿨타임 (탄창 대신): 들고 있는 무기의 쿨타임이 0.4초 이상이면 조준선 바깥에 차오르는 점 고리
            var lp = _gc != null ? _gc.Local : null;
            var cw = GameSession.MyWeapon;
            if (lp != null && cw != null && cw.FireIntervalMs >= 400 && !lp.GrenadeMode)
            {
                float left01 = lp.CooldownLeft01(GameSession.AmmoSlot);
                if (left01 > 0f) Ring(c, ring + UiKit.Px(7), 1f - left01, new Color(1f, 0.85f, 0.4f, 0.95f), new Color(0f, 0f, 0f, 0.35f), 32);
            }
        }

        static Texture2D s_ring;
        /// <summary>십자선 원: 128px, 위·아래·왼쪽·오른쪽이 끊긴 네 조각 고리 (흰 고리 + 검은 테두리, 부드러운 가장자리). 색은 GUI.color로 곱한다</summary>
        static Texture2D RingTexture
        {
            get
            {
                if (s_ring != null) return s_ring;
                const int N = 128;
                s_ring = new Texture2D(N, N, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, name = "CrosshairRing" };
                var px = new Color32[N * N];
                float cx = (N - 1) * 0.5f;
                const float rOuter = 62f, white = 8f, border = 3.5f;
                const float gapDeg = 15f;       // 끊긴 자리 반폭 (도)
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        float dx = x - cx, dy = y - cx;
                        float d = Mathf.Sqrt(dx * dx + dy * dy);
                        // 가장 가까운 축(0·90·180·270°)까지 각도 → 끊긴 자리면 0 (경계 부드럽게, 테두리는 조금 더 넓게)
                        float ang = Mathf.Abs(Mathf.Repeat(Mathf.Atan2(dy, dx) * Mathf.Rad2Deg + 45f, 90f) - 45f);
                        float arcLen = d * Mathf.Deg2Rad;       // 1도당 픽셀
                        float aGapW = Mathf.Clamp01((ang - gapDeg) * arcLen + 0.5f);
                        float aGapB = Mathf.Clamp01((ang - gapDeg) * arcLen + border + 0.5f);
                        float aAll = Mathf.Clamp01(rOuter - d + 0.5f) * Mathf.Clamp01(d - (rOuter - white - border * 2f) + 0.5f) * aGapB;
                        float aWhite = Mathf.Clamp01(rOuter - border - d + 0.5f) * Mathf.Clamp01(d - (rOuter - border - white) + 0.5f) * aGapW;
                        byte v = (byte)(255f * Mathf.Clamp01(aWhite / Mathf.Max(0.001f, aAll)));
                        px[y * N + x] = new Color32(v, v, v, (byte)(255f * Mathf.Max(aAll * 0.8f, aWhite)));
                    }
                s_ring.SetPixels32(px);
                s_ring.Apply();
                return s_ring;
            }
        }

        /// <summary>v10 구르기 게이지 (20.1): 내 체력 바 아래 단추 2개. 차는 중이면 회색 작은 점, 다 차면 초록 + 퍼지는 고리</summary>
        static readonly float[] s_pipReadyAt = { -10f, -10f };
        static readonly bool[] s_pipWasReady = { true, true };
        void DrawRollPips(float x, float y)
        {
            var lp = _gc.Local;
            if (lp == null || _gc.LocalView == null || _gc.LocalView.IsDowned) return;
            float r = UiKit.Px(5), gapX = UiKit.Px(15);
            for (int i = 0; i < 2; i++)
            {
                float charge = Mathf.Clamp01(lp.Stamina / GameSession.StaminaRoll - i);
                bool ready = charge >= 0.999f;
                if (ready && !s_pipWasReady[i]) s_pipReadyAt[i] = Time.time;
                s_pipWasReady[i] = ready;
                var c = new Vector2(x + (i - 0.5f) * gapX, y);
                Ring(c, r, 1f, new Color(1, 1, 1, 0.9f), Color.white, 14);
                if (ready)
                {
                    float d = r * 1.5f;
                    UiKit.Rect(new Rect(c.x - d / 2, c.y - d / 2, d, d), new Color(0.35f, 0.95f, 0.45f));
                    float e = (Time.time - s_pipReadyAt[i]) / 0.35f;
                    if (e < 1f) Ring(c, r * (1f + 1.4f * e), 1f, new Color(0.5f, 1f, 0.6f, 1f - e), Color.clear, 18);
                }
                else
                {
                    float d = Mathf.Max(2f, r * (0.4f + 0.8f * charge));
                    UiKit.Rect(new Rect(c.x - d / 2, c.y - d / 2, d, d), new Color(0.6f, 0.6f, 0.6f, 0.9f));
                }
            }
        }

        // 마우스 위치 (IMGUI 좌표가 아닌 화면 좌표, 아래가 0). 없으면 null. 2026-12-10: 가상 커서 (잠금 중이면 게임이 움직이는 커서)
        static Vector2? MouseScreen()
        {
#if ENABLE_INPUT_SYSTEM
            var m = UnityEngine.InputSystem.Mouse.current;
            if (m != null) return VirtualCursor.Position;
#endif
            return null;
        }

        /// <summary>화살표 모양 가상 커서 (IMGUI 좌표, 끝 = p)</summary>
        static void DrawArrowCursor(Vector2 p)
        {
            float s = Mathf.Max(1f, UiKit.Px(1.4f));
            for (int i = 0; i < 14; i++)
            {
                float w = Mathf.Max(1f, i * 0.62f) * s;
                UiKit.Rect(new Rect(p.x - s, p.y + i * s - s, w + s * 2, s * 1.2f + s), new Color(0, 0, 0, 0.85f));
            }
            for (int i = 0; i < 13; i++)
            {
                float w = Mathf.Max(1f, i * 0.62f) * s;
                UiKit.Rect(new Rect(p.x, p.y + i * s, w, s * 1.2f), Color.white);
            }
        }

        // 마우스가 가리키는 파괴 가능 엄폐물 (지면 y=0 또는 상자 윗면 y=2.0 평면과의 교점에서 0.5m 이내 칸)
        static int HoveredCover(Camera cam)
        {
            var mp = MouseScreen();
            if (cam == null || mp == null) return -1;
            var ray = cam.ScreenPointToRay(mp.Value);
            foreach (float h in new[] { CoverManager.IntactHeight, 0f })
            {
                if (Mathf.Abs(ray.direction.y) < 1e-4f) continue;
                float t = (h - ray.origin.y) / ray.direction.y;
                if (t <= 0) continue;
                var p = ray.origin + ray.direction * t;
                int cx = Mathf.FloorToInt(p.x), cz = Mathf.FloorToInt(p.z);
                int best = -1; float bestD = 0.5f;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int id = ObstacleMap.CoverAt(cx + dx, cz + dz);
                        if (id < 0) continue;
                        float nx = Mathf.Clamp(p.x, cx + dx, cx + dx + 1), nz = Mathf.Clamp(p.z, cz + dz, cz + dz + 1);
                        float d = new Vector2(p.x - nx, p.z - nz).magnitude;
                        if (d <= bestD) { bestD = d; best = id; }
                    }
                if (best >= 0) return best;
            }
            return -1;
        }

        // 파괴 가능 엄폐물: 마우스로 가리킨 것만 — 멀쩡하면 체력 바, 파괴됐으면 재생 게이지(남은 초, 1초 단위) (3.6)
        void DrawCoverBars(Camera cam)
        {
            var cm = _gc.Covers;
            if (cam == null || cm == null || _gc.ShowMinimap) return;
            var c = cm.Get(HoveredCover(cam));
            if (c == null) return;
            float w = UiKit.Px(54), h = UiKit.Px(7);
            var lab = UiKit.Sized(UiKit.LabelCenter, 12);
            float top = c.Destroyed ? CoverManager.BrokenHeight : CoverManager.IntactHeight;
            Vector3 sp = cam.WorldToScreenPoint(new Vector3(c.Center.x, top + 0.4f, c.Center.y));
            if (sp.z < 0) return;
            var r = new Rect(sp.x - w / 2, Screen.height - sp.y - h, w, h);
            UiKit.Rect(new Rect(r.x - 1, r.y - 1, r.width + 2, r.height + 2), new Color(0, 0, 0, 0.7f));
            if (c.Destroyed)
            {
                int remain = CoverManager.RemainingSeconds(c);
                float fill = c.RegenSec > 0 ? 1f - (float)remain / c.RegenSec : 1f;
                UiKit.Rect(new Rect(r.x, r.y, r.width * Mathf.Clamp01(fill), r.height), new Color(0.4f, 0.75f, 1f, 0.95f));
                UiKit.ShadowLabel(new Rect(r.x - UiKit.Px(20), r.y - UiKit.Px(17), r.width + UiKit.Px(40), UiKit.Px(16)),
                    remain > 0 ? $"재생 {remain}초" : "재생 대기", lab, new Color(0.8f, 0.92f, 1f));
            }
            else
            {
                float fill = c.MaxHp > 0 ? (float)c.Hp / c.MaxHp : 0f;
                UiKit.Rect(new Rect(r.x, r.y, r.width * fill, r.height), new Color(1f, 0.55f, 0.25f, 0.95f));
                UiKit.ShadowLabel(new Rect(r.x - UiKit.Px(20), r.y - UiKit.Px(17), r.width + UiKit.Px(40), UiKit.Px(16)),
                    $"{c.Hp}/{c.MaxHp}", lab, new Color(1f, 0.85f, 0.7f));
            }
        }

        // 화면 밖 에어드랍·투하 예정 위치 방향 화살표 (12.3): 화면 가장자리에 작은 세모 + 거리(·남은 초)
        static Texture2D s_triFill, s_triOutline;
        static Texture2D Triangle(bool filled)
        {
            const int N = 32;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[N * N];
            // 오른쪽(+X)을 가리키는 세모: 꼭짓점 (N-2, N/2), 밑변 x=2
            Vector2 a = new Vector2(N - 2, N / 2f), b = new Vector2(2, 3), c = new Vector2(2, N - 3);
            float Edge(Vector2 p0, Vector2 p1, Vector2 p) => (p1.x - p0.x) * (p.y - p0.y) - (p1.y - p0.y) * (p.x - p0.x);
            float area = Edge(a, b, c);
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    float w0 = Edge(b, c, p) / area, w1 = Edge(c, a, p) / area, w2 = Edge(a, b, p) / area;
                    bool inside = w0 >= 0 && w1 >= 0 && w2 >= 0;
                    bool edge = inside && Mathf.Min(w0, Mathf.Min(w1, w2)) < 0.12f;
                    px[y * N + x] = (filled ? inside : edge) ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 0);
                }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        void DrawAirdropArrows(Camera cam)
        {
            var cm = _gc.Containers;
            if (cam == null || cm == null || _gc.ShowMinimap) return;
            if (s_triFill == null) { s_triFill = Triangle(true); s_triOutline = Triangle(false); }
            var me = _gc.LocalView.PosXZ;
            var lab = UiKit.Sized(UiKit.LabelCenter, 12);
            void Arrow(Vector2 world, bool forecast)
            {
                Vector3 sp = cam.WorldToScreenPoint(new Vector3(world.x, 0.5f, world.y));
                bool behind = sp.z < 0;
                var gui = new Vector2(sp.x, Screen.height - sp.y);
                if (!behind && gui.x >= 0 && gui.x <= Screen.width && gui.y >= 0 && gui.y <= Screen.height) return;   // 화면 안이면 표시 안 함
                var center = new Vector2(Screen.width / 2f, Screen.height / 2f);
                var dir = gui - center;
                if (behind) dir = -dir;
                if (dir.sqrMagnitude < 1e-3f) return;
                float margin = UiKit.Px(24);
                float hx = Screen.width / 2f - margin, hy = Screen.height / 2f - margin;
                float k = Mathf.Min(hx / Mathf.Max(1e-3f, Mathf.Abs(dir.x)), hy / Mathf.Max(1e-3f, Mathf.Abs(dir.y)));
                var pos = center + dir * k;
                float ang = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
                float size = UiKit.Px(18);
                var old = GUI.matrix;
                var oldC = GUI.color;
                GUIUtility.RotateAroundPivot(ang, pos);
                GUI.color = new Color(1f, 0.55f, 0.1f, forecast ? 0.95f : 1f);
                GUI.DrawTexture(new Rect(pos.x - size / 2, pos.y - size / 2, size, size), forecast ? s_triOutline : s_triFill);
                GUI.matrix = old;
                GUI.color = oldC;
                // 거리 (투하 예정은 남은 초도) — 세모 안쪽(화면 중심 쪽)에
                var lp = pos - dir.normalized * UiKit.Px(26);
                int dist = Mathf.RoundToInt((world - me).magnitude);
                string text = forecast ? $"{dist}m · {cm.ForecastRemainingSeconds / 60}:{cm.ForecastRemainingSeconds % 60:00}" : $"{dist}m";
                UiKit.ShadowLabel(new Rect(lp.x - UiKit.Px(50), lp.y - UiKit.Px(9), UiKit.Px(100), UiKit.Px(18)), text, lab, new Color(1f, 0.85f, 0.5f));
            }
            foreach (var ad in cm.Airdrops) Arrow(ad.Pos, false);
            foreach (var fp in cm.ForecastPositions) Arrow(fp, true);

            // v8: 가장 가까운 점령 가능 깃발(공격, 채운 진영색) · 공격받는 내 구역(수비, 테두리) · 파티원(연두) (18.9, 18.11)
            if (_gc.LocalDead) return;
            if (TerritoryManager.NearestAttackFlag(me, out var atk)) ColoredArrow(cam, atk.Pos, GameSession.TeamColor(GameSession.MyTeam), true, $"공격 {WarSession.Label(atk.Region)}", me);
            foreach (var f in TerritoryManager.AttackedOwnFlags()) ColoredArrow(cam, f.Pos, new Color(1f, 0.75f, 0.3f), false, $"수비 {WarSession.Label(f.Region)}", me);
            if (_gc.Party != null)
                foreach (var m in _gc.Party.Members)
                    if (m.Id != GameSession.MyPlayerId && m.HasPos && m.Alive && !_gc.Remotes.ContainsKey(m.Id))
                        ColoredArrow(cam, m.Pos, GameSession.ColorParty, true, m.Name, me);
        }

        // 화면 밖 지점 방향 세모 + 설명 (에어드랍 화살표와 같은 모양)
        void ColoredArrow(Camera cam, Vector2 world, Color color, bool filled, string label, Vector2 me)
        {
            Vector3 sp = cam.WorldToScreenPoint(new Vector3(world.x, 0.5f, world.y));
            bool behind = sp.z < 0;
            var gui = new Vector2(sp.x, Screen.height - sp.y);
            if (!behind && gui.x >= 0 && gui.x <= Screen.width && gui.y >= 0 && gui.y <= Screen.height) return;
            var center = new Vector2(Screen.width / 2f, Screen.height / 2f);
            var dir = gui - center;
            if (behind) dir = -dir;
            if (dir.sqrMagnitude < 1e-3f) return;
            float margin = UiKit.Px(24);
            float k = Mathf.Min((Screen.width / 2f - margin) / Mathf.Max(1e-3f, Mathf.Abs(dir.x)), (Screen.height / 2f - margin) / Mathf.Max(1e-3f, Mathf.Abs(dir.y)));
            var pos = center + dir * k;
            float size = UiKit.Px(18);
            var old = GUI.matrix;
            var oldC = GUI.color;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg, pos);
            GUI.color = color;
            GUI.DrawTexture(new Rect(pos.x - size / 2, pos.y - size / 2, size, size), filled ? s_triFill : s_triOutline);
            GUI.matrix = old;
            GUI.color = oldC;
            var lp = pos - dir.normalized * UiKit.Px(30);
            int dist = Mathf.RoundToInt((world - me).magnitude);
            UiKit.ShadowLabel(new Rect(lp.x - UiKit.Px(70), lp.y - UiKit.Px(9), UiKit.Px(140), UiKit.Px(18)), $"{label} {dist}m", UiKit.Sized(UiKit.LabelCenter, 12), Color.Lerp(color, Color.white, 0.4f));
        }

        // v8 투하 예정 위치 월드 표시의 남은 초 (18.8)
        void DrawForecastLabels(Camera cam)
        {
            var cm = _gc.Containers;
            if (cam == null || cm == null || _gc.ShowMinimap || cm.ForecastPositions.Count == 0) return;
            int sec = cm.ForecastRemainingSeconds;
            var lab = UiKit.Sized(UiKit.LabelCenter, 16);
            foreach (var fp in cm.ForecastPositions)
            {
                Vector3 sp = cam.WorldToScreenPoint(new Vector3(fp.x, 3.5f, fp.y));
                if (sp.z < 0 || sp.x < 0 || sp.x > Screen.width || sp.y < 0 || sp.y > Screen.height) continue;
                UiKit.ShadowLabel(new Rect(sp.x - UiKit.Px(80), Screen.height - sp.y - UiKit.Px(12), UiKit.Px(160), UiKit.Px(24)),
                    $"<b>투하 예정 {sec / 60}:{sec % 60:00}</b>", lab, new Color(1f, 0.75f, 0.35f));
            }
        }

        void DrawNameplates(Camera cam)
        {
            if (cam == null) return;
            var style = UiKit.Sized(UiKit.LabelCenter, 15);
            float barW = UiKit.Px(60), barH = UiKit.Px(6);
            var mouse = MouseScreen();
            float hover = UiKit.Px(40);

            void Plate(CharacterView v, bool local)
            {
                if (v == null || v.IsDying || !v.FogVisible) return;     // v10: 시야 밖이면 이름·체력 없음
                Vector3 sp = cam.WorldToScreenPoint(v.transform.position + Vector3.up * (v.IsDowned ? 1.4f : 2.4f));
                if (sp.z < 0 || sp.x < -100 || sp.x > Screen.width + 100 || sp.y < -100 || sp.y > Screen.height + 100) return;
                float x = sp.x, y = Screen.height - sp.y;
                // 이름표 색 (18.10): 나 흰색 / 파티원 연두 / 진영색
                var nameColor = local ? Color.white : v.IsPartyMember ? GameSession.ColorParty : !v.IsAlly ? new Color(1f, 0.55f, 0.5f) : Color.Lerp(GameSession.TeamColor(v.Team), Color.white, 0.35f);
                // 생존전: 적 이름은 숨긴다 (나·파티원만)
                bool showName = local || v.IsPartyMember || !GameSession.IsBR;
                if (showName) UiKit.ShadowLabel(new Rect(x - 100, y - UiKit.Px(30), 200, UiKit.Px(22)), v.DisplayName, style, nameColor);
                // v9 빈사 (19.15): 빈사 체력(주황), 살리는 중이면 원형 게이지. v10: 적의 빈사 체력은 마우스를 올렸을 때만
                bool hovered = false;
                if (!local && mouse != null)
                {
                    Vector3 body0 = cam.WorldToScreenPoint(v.transform.position + Vector3.up * (v.IsDowned ? 0.5f : 1.0f));
                    hovered = (new Vector2(body0.x, body0.y) - mouse.Value).sqrMagnitude <= hover * hover;
                }
                if (v.IsDowned && !local && !v.IsAlly && !hovered) return;
                if (v.IsDowned)
                {
                    UiKit.Bar(new Rect(x - barW / 2, y - UiKit.Px(6), barW, barH), v.DownedHpNow / GameSession.DownedHpMax,
                        new Color(1f, 0.6f, 0.15f), new Color(0, 0, 0, 0.6f));
                    UiKit.ShadowLabel(new Rect(x - 100, y + UiKit.Px(2), 200, UiKit.Px(18)), "빈사", UiKit.Sized(UiKit.LabelCenter, 12), new Color(1f, 0.75f, 0.4f));
                    var net0 = NetworkManager.Instance;
                    if (v.ReviveEndMs > 0 && net0 != null)
                    {
                        float k = 1f - Mathf.Clamp01((float)((v.ReviveEndMs - net0.EstServerNow) / (GameSession.ReviveSeconds * 1000.0)));
                        var c0 = new Vector2(x, y - UiKit.Px(50));
                        Ring(c0, UiKit.Px(16), k, GameSession.ColorParty, new Color(1, 1, 1, 0.25f), 28);
                        UiKit.ShadowLabel(new Rect(c0.x - 40, c0.y - UiKit.Px(9), 80, UiKit.Px(18)), $"{k * 100:0}%", UiKit.Sized(UiKit.LabelCenter, 11));
                    }
                    return;
                }
                // 다른 플레이어 체력 바는 마우스로 가리킬 때만 (12.3). v10: 파티원은 항상
                if (!local && !v.IsPartyMember && !hovered) return;
                float t = v.MaxHp > 0 ? (float)v.Hp / v.MaxHp : 0;
                UiKit.Bar(new Rect(x - barW / 2, y - UiKit.Px(6), barW, barH), t,
                    local ? new Color(0.3f, 0.75f, 1f) : v.IsAlly ? new Color(0.45f, 0.9f, 0.45f) : new Color(0.95f, 0.3f, 0.25f), new Color(0, 0, 0, 0.6f));
                if (local) DrawRollPips(x, y + UiKit.Px(8));
            }

            foreach (var r in _gc.RemoteCharacters) Plate(r, false);
            Plate(_gc.LocalView, true);
        }

        void DrawKillFeed()
        {
            float y = TopPillsBottom + UiKit.Px(10);
            var style = UiKit.Sized(UiKit.Label, 16);
            foreach (var f in _gc.Feed)
            {
                UiKit.ShadowLabel(new Rect(UiKit.Px(12), y, UiKit.Px(500), UiKit.Px(24)), f.Text, style, new Color(1f, 0.85f, 0.6f));
                y += UiKit.Px(24);
            }
        }

        void DrawTop3()
        {
            float w = UiKit.Px(230), row = UiKit.Px(28);
            var top = GameSession.Top3;
            float h = UiKit.Px(40) + row * Mathf.Max(1, top.Count) + UiKit.Px(8);
            float y = _cornerMapBottom > 0 ? _cornerMapBottom + UiKit.Px(12) : UiKit.Px(16);
            var r = new Rect(Screen.width - w - UiKit.Px(16), y, w, h);
            UiKit.Card(r, UiKit.Px(16));
            GUI.Label(new Rect(r.x + UiKit.Px(14), r.y + UiKit.Px(6), w, UiKit.Px(28)), "TOP 3", UiKit.InkStyle(17, TextAnchor.MiddleLeft));
            var style = UiKit.InkStyle(16, TextAnchor.MiddleLeft, false);
            var right = UiKit.InkStyle(16, TextAnchor.MiddleRight);
            float ry = r.y + UiKit.Px(38);
            if (top.Count == 0)
                GUI.Label(new Rect(r.x + UiKit.Px(14), ry, w, row), "-", style);
            Color[] medal = { UiKit.Gold, new Color(0.78f, 0.82f, 0.88f), new Color(0.88f, 0.6f, 0.36f) };
            foreach (var e in top)
            {
                bool me = e.PlayerId == GameSession.MyPlayerId;
                var c = e.Rank >= 1 && e.Rank <= 3 ? medal[e.Rank - 1] : UiKit.Track;
                var mc = new Vector2(r.x + UiKit.Px(24), ry + row * 0.5f);
                UiKit.Circle(mc, UiKit.Px(11), UiKit.Ink);
                UiKit.Circle(mc, UiKit.Px(9), c);
                GUI.Label(new Rect(mc.x - UiKit.Px(10), mc.y - UiKit.Px(10), UiKit.Px(20), UiKit.Px(20)), e.Rank.ToString(), UiKit.InkStyle(12));
                UiKit.Circle(new Vector2(r.x + UiKit.Px(46), mc.y), UiKit.Px(4), GameSession.TeamColor(e.Team));
                GUI.Label(new Rect(r.x + UiKit.Px(56), ry, w - UiKit.Px(130), row), me ? $"<b>{e.Name}</b>" : e.Name, style);
                GUI.Label(new Rect(r.x, ry, w - UiKit.Px(14), row), e.Score.ToString(), right);
                ry += row;
            }
        }

        void DrawHitMarker()
        {
            float age = Time.time - _gc.LastHitMarkerTime;
            if (age > 0.15f) return;
#if ENABLE_INPUT_SYSTEM
            var mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse == null) return;
            var mp = CameraRig.Shoulder ? new Vector2(Screen.width * 0.5f, Screen.height * 0.5f) : VirtualCursor.Position;
            float x = mp.x, y = Screen.height - mp.y;
            float s = UiKit.Px(10), th = UiKit.Px(3);
            var c = new Color(1f, 1f, 1f, 1f - age / 0.15f);
            var m = GUI.matrix;
            GUIUtility.RotateAroundPivot(45, new Vector2(x, y));
            UiKit.Rect(new Rect(x - s, y - th / 2, s * 2, th), c);
            UiKit.Rect(new Rect(x - th / 2, y - s, th, s * 2), c);
            GUI.matrix = m;
#endif
        }

        /// <summary>v8 상단 가운데 (18.11): 영토 비율 바 L 47 : 53 R + 진영 인원 + 영토 알림</summary>
        void DrawWarBar()
        {
            float w = UiKit.Px(460), h = UiKit.Px(34);
            var r = new Rect((Screen.width - w) * 0.5f, CompassBottom + UiKit.Px(8), w, h);
            UiKit.Round(r, new Color(0, 0, 0, 0.5f), h * 0.5f);
            // v9: 블루 · 중립 · 레드 구역 수 (35구역)
            int l = WarSession.CountOwned(GameSession.TeamL), rr = WarSession.CountOwned(GameSession.TeamR), nn = WarSession.Regions - l - rr;
            var bar = new Rect(r.x + UiKit.Px(80), r.y + UiKit.Px(8), w - UiKit.Px(160), h - UiKit.Px(16));
            float wl = bar.width * l / WarSession.Regions, wn = bar.width * nn / WarSession.Regions;
            UiKit.Rect(new Rect(bar.x, bar.y, wl, bar.height), GameSession.TeamColor(GameSession.TeamL));
            UiKit.Rect(new Rect(bar.x + wl, bar.y, wn, bar.height), GameSession.ColorNeutral * 0.8f);
            UiKit.Rect(new Rect(bar.x + wl + wn, bar.y, bar.width - wl - wn, bar.height), GameSession.TeamColor(GameSession.TeamR));
            UiKit.Rect(new Rect(bar.x + bar.width * 0.5f - 1, bar.y - 2, 2, bar.height + 4), new Color(1, 1, 1, 0.7f));
            var lab = UiKit.Sized(UiKit.LabelCenter, 16);
            UiKit.ShadowLabel(bar, nn > 0 ? $"<b>{l} : {nn} : {rr}</b>" : $"<b>{l} : {rr}</b>", lab);
            var side = UiKit.Sized(UiKit.LabelCenter, 14);
            UiKit.ShadowLabel(new Rect(r.x, r.y, UiKit.Px(80), h), $"A팀 {WarSession.TeamCountL}", side, GameSession.TeamColor(GameSession.TeamL));
            UiKit.ShadowLabel(new Rect(r.xMax - UiKit.Px(80), r.y, UiKit.Px(80), h), $"B팀 {WarSession.TeamCountR}", side, GameSession.TeamColor(GameSession.TeamR));
            if (GameSession.OnlineCount > 0)
                UiKit.ShadowLabel(new Rect(r.x, r.yMax + 1, w, UiKit.Px(16)), $"접속 {GameSession.OnlineCount:N0}명", UiKit.Sized(UiKit.LabelCenter, 11), new Color(1, 1, 1, 0.5f));

            // 영토 알림 (공격받는 중·고립·점령·상실)
            var tm = _gc.Territory;
            if (tm == null) return;
            float y = r.yMax + UiKit.Px(64);
            foreach (var n in tm.Notices)
            {
                float a = Mathf.Clamp01((5f - (Time.time - n.Time)) / 0.6f);
                var c = n.Color; c.a = a;
                UiKit.ShadowLabel(new Rect(0, y, Screen.width, UiKit.Px(24)), $"<b>{n.Text}</b>", UiKit.Sized(UiKit.LabelCenter, 18), c);
                y += UiKit.Px(24);
            }
        }

        /// <summary>v9 점령 영역 안내 (19.3): 원(6m) 안에 서 있으면 서버가 점령·방어 인원으로 센다. F 없음</summary>
        void DrawZonePrompt(Camera cam)
        {
            var cm = _gc.Containers;
            if (cm == null || cam == null || cm.ZoneRegion < 0 || !WarSession.TryFlag(cm.ZoneRegion, out var f)) return;
            Vector3 sp = cam.WorldToScreenPoint(new Vector3(f.Pos.x, 4.3f, f.Pos.y));
            if (sp.z < 0) return;
            var c = new Vector2(sp.x, Screen.height - sp.y);
            var s = WarSession.State[f.Region];
            byte owner = WarSession.Owner[f.Region];
            byte me = GameSession.MyTeam;
            float rad = UiKit.Px(26);
            UiKit.Rect(new Rect(c.x - rad * 0.7f, c.y - rad * 0.7f, rad * 1.4f, rad * 1.4f), new Color(0, 0, 0, 0.35f));
            Ring(c, rad, s.Progress / 100f, WarSession.GaugeColor(f.Region), new Color(1, 1, 1, 0.25f));
            UiKit.ShadowLabel(new Rect(c.x - rad, c.y - rad, rad * 2, rad * 2), $"{s.Progress}%", UiKit.Sized(UiKit.LabelCenter, 13));
            // 내 쪽·상대 쪽 영역 안 인원
            bool mineIsProg = s.ProgTeam == me;
            int mine = mineIsProg ? s.Attackers : s.Defenders, theirs = mineIsProg ? s.Defenders : s.Attackers;
            string count = $"<color=#9fd0ff>아군 {mine}</color> <color=#ffb0a0>적 {theirs}</color>";
            string text;
            if (owner == me) text = s.Progress > 0 ? $"방어 중  {count}" : $"내 구역  <color=#bbbbbb>({WarSession.Label(f.Region)})</color>";
            else if (WarSession.CapturableBy(me, f.Region)) text = $"{(owner == GameSession.TeamNeutral ? "중립 " : "")}점령 중  {count}";
            else text = $"<color=#bbbbbb>점령 불가 — 아군 영토와 맞닿은 구역만 ({WarSession.Label(f.Region)})</color>";
            var r = new Rect(c.x - UiKit.Px(190), c.y + rad + UiKit.Px(6), UiKit.Px(380), UiKit.Px(30));
            UiKit.Panel(new Rect(r.x + UiKit.Px(20), r.y, r.width - UiKit.Px(40), r.height), 0.5f);
            UiKit.ShadowLabel(r, text, UiKit.Sized(UiKit.LabelCenter, 16));
        }

        /// <summary>v9 스태미나 원형 게이지 (19.8): 내 캐릭터 오른쪽 아래, 가득 차 있으면 숨김. 바닥나면 빨강</summary>
        void DrawStamina(Camera cam)
        {
            var lp = _gc.Local;
            if (cam == null || lp == null || _gc.LocalView == null || _gc.LocalView.IsDowned) return;
            float st = lp.Stamina / GameSession.StaminaMax;
            if (st >= 0.999f && !lp.Exhausted) return;
            Vector3 sp = cam.WorldToScreenPoint(_gc.LocalView.transform.position + Vector3.up * 1.0f);
            if (sp.z < 0) return;
            var c = new Vector2(sp.x + UiKit.Px(44), Screen.height - sp.y + UiKit.Px(10));
            float rad = UiKit.Px(14);
            var fill = lp.Exhausted ? new Color(1f, 0.35f, 0.3f) : (st < GameSession.StaminaRoll / GameSession.StaminaMax ? new Color(1f, 0.75f, 0.3f) : new Color(0.55f, 0.95f, 0.45f));
            UiKit.Rect(new Rect(c.x - rad * 0.6f, c.y - rad * 0.6f, rad * 1.2f, rad * 1.2f), new Color(0, 0, 0, 0.3f));
            Ring(c, rad, st, fill, new Color(1, 1, 1, 0.18f), 24);
            // 구르기 기준선 (30): 원 둘레의 작은 흰 점
            float a = GameSession.StaminaRoll / GameSession.StaminaMax * Mathf.PI * 2f;
            var p = new Vector2(c.x + Mathf.Sin(a) * (rad + UiKit.Px(5)), c.y - Mathf.Cos(a) * (rad + UiKit.Px(5)));
            UiKit.Rect(new Rect(p.x - 2, p.y - 2, 4, 4), new Color(1, 1, 1, 0.8f));
        }

        /// <summary>v9 피해 숫자 (19.14): 내가 준 피해 노랑 · 받은 피해 빨강 · 빈사 대상 주황, 0.9초 동안 떠오르며 사라짐</summary>
        void DrawDamageNumbers(Camera cam)
        {
            if (cam == null || _gc.DamageNumbers.Count == 0) return;
            var style = new GUIStyle(UiKit.Sized(UiKit.LabelCenter, 20)) { fontStyle = FontStyle.Bold };
            foreach (var d in _gc.DamageNumbers)
            {
                float age = Time.time - d.Time;
                float k = Mathf.Clamp01(age / 0.9f);
                Vector3 sp = cam.WorldToScreenPoint(d.World + Vector3.up * (k * 1.6f));
                if (sp.z < 0) continue;
                var col = d.Heal ? new Color(0.4f, 1f, 0.45f) : d.ToMe ? new Color(1f, 0.35f, 0.3f) : d.Downed ? new Color(1f, 0.65f, 0.25f) : new Color(1f, 0.95f, 0.4f);
                col.a = 1f - k * k;
                float scale = 1f + 0.35f * Mathf.Clamp01(1f - age / 0.12f);   // 처음에 살짝 크게
                var st = new GUIStyle(style) { fontSize = Mathf.RoundToInt(style.fontSize * scale) };
                UiKit.ShadowLabel(new Rect(sp.x - 60, Screen.height - sp.y - UiKit.Px(14), 120, UiKit.Px(28)), d.Heal ? $"+{d.Value}" : d.Value.ToString(), st, col);
            }
        }

        GUIStyle _popStyle;

        /// <summary>팡팡식 히트 텍스트: 0.12초 동안 크게 튀어나왔다가 제자리로, 떠오르며 끝 30%에서 사라진다. 굵은 외곽선</summary>
        void DrawPopTexts(Camera cam)
        {
            if (cam == null || _gc.PopTexts.Count == 0) return;
            if (_popStyle == null) _popStyle = new GUIStyle(UiKit.LabelCenter) { fontStyle = FontStyle.Bold, richText = false, clipping = TextClipping.Overflow };
            foreach (var p in _gc.PopTexts)
            {
                float life = p.Big ? GameController.PopBigLife : GameController.PopLife;
                float age = Time.time - p.Time;
                float k = Mathf.Clamp01(age / life);
                float ease = 1f - (1f - k) * (1f - k);
                Vector3 sp = cam.WorldToScreenPoint(p.World + Vector3.up * (ease * (p.Big ? 0.6f : 1.0f)));
                if (sp.z < 0) continue;
                float pop = age < 0.12f ? Mathf.Lerp(0.3f, 1.3f, age / 0.12f) : age < 0.22f ? Mathf.Lerp(1.3f, 1f, (age - 0.12f) / 0.1f) : 1f;
                float a = k < 0.7f ? 1f : 1f - (k - 0.7f) / 0.3f;
                _popStyle.fontSize = Mathf.Max(8, Mathf.RoundToInt(UiKit.Px(p.Big ? 34 : 24) * pop));
                float w = UiKit.Px(400), h = UiKit.Px(60);
                var r = new Rect(sp.x - w * 0.5f, Screen.height - sp.y - h * 0.5f, w, h);
                // 외곽선: 8방향으로 어두운 글자를 먼저 그린다
                float o = Mathf.Max(1f, UiKit.Px(p.Big ? 3 : 2));
                _popStyle.normal.textColor = new Color(0.12f, 0.05f, 0.05f, 0.9f * a);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                        if (dx != 0 || dy != 0) GUI.Label(new Rect(r.x + dx * o, r.y + dy * o, r.width, r.height), p.Text, _popStyle);
                var c = p.Color; c.a = a;
                _popStyle.normal.textColor = c;
                GUI.Label(r, p.Text, _popStyle);
            }
        }

        /// <summary>v9 살리기 안내 (19.15): 2m 안 빈사 아군 → "F 누르고 있기", 살리는 중이면 원형 게이지</summary>
        void DrawRevivePrompt(Camera cam)
        {
            var cm = _gc.Containers;
            if (cm == null || cam == null || cm.ReviveTarget == 0 || !_gc.Remotes.TryGetValue(cm.ReviveTarget, out var rc) || rc == null) return;
            Vector3 sp = cam.WorldToScreenPoint(rc.transform.position + Vector3.up * 0.6f);
            if (sp.z < 0) return;
            var c = new Vector2(sp.x, Screen.height - sp.y);
            string text;
            var net = NetworkManager.Instance;
            if (cm.Reviving && rc.ReviveEndMs > 0 && net != null)
            {
                float remain = Mathf.Max(0f, (float)((rc.ReviveEndMs - net.EstServerNow) / 1000.0));
                text = $"{rc.DisplayName} 살리는 중... {remain:0.0}초  <color=#bbbbbb>(2m 안에서 계속 누르기)</color>";
            }
            else text = $"<b>F</b> 누르고 있기: <color=#b9f28c>{rc.DisplayName}</color> 살리기  <color=#bbbbbb>(5초)</color>";
            var r = new Rect(c.x - UiKit.Px(200), c.y + UiKit.Px(24), UiKit.Px(400), UiKit.Px(30));
            UiKit.Panel(new Rect(r.x + UiKit.Px(20), r.y, r.width - UiKit.Px(40), r.height), 0.5f);
            UiKit.ShadowLabel(r, text, UiKit.Sized(UiKit.LabelCenter, 16));
        }

        /// <summary>v9 내가 빈사 (19.15, 19.16): 빈사 체력 · 부활 타이머(사망하면 이 시각에 부활) · 살리는 중</summary>
        void DrawDownedPanel()
        {
            var v = _gc.LocalView;
            var net = NetworkManager.Instance;
            float w = UiKit.Px(520), h = UiKit.Px(112);
            var r = new Rect((Screen.width - w) / 2, Screen.height * 0.24f, w, h);
            UiKit.Panel(r, 0.7f);
            Border(r, UiKit.Px(2), new Color(1f, 0.6f, 0.2f, 0.9f));
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(8), w, UiKit.Px(32)), "<b>빈사</b>  <color=#dddddd>아군이 2m 안에서 F를 누르고 있으면 살아납니다</color>",
                UiKit.Sized(UiKit.LabelCenter, 19), new Color(1f, 0.75f, 0.4f));
            var bar = new Rect(r.x + UiKit.Px(20), r.y + UiKit.Px(46), w - UiKit.Px(40), UiKit.Px(18));
            float hp = v != null ? v.DownedHpNow : 0f;
            UiKit.Bar(bar, hp / GameSession.DownedHpMax, new Color(1f, 0.55f, 0.15f), new Color(0.15f, 0.15f, 0.15f, 0.9f));
            GUI.Label(bar, $"빈사 체력 {Mathf.CeilToInt(hp)}", UiKit.Sized(UiKit.LabelCenter, 13));
            string line;
            if (v != null && v.ReviveEndMs > 0 && net != null)
            {
                float remain = Mathf.Max(0f, (float)((v.ReviveEndMs - net.EstServerNow) / 1000.0));
                line = $"<color=#b9f28c>{_gc.NameOf(v.ReviverId)} 님이 살리는 중 · {remain:0.0}초</color>";
            }
            else
            {
                int sec = net != null && _gc.DownedRespawnAtMs > 0 ? Mathf.Max(0, Mathf.CeilToInt((float)((_gc.DownedRespawnAtMs - net.EstServerNow) / 1000.0))) : 0;
                line = $"천천히 기어갈 수 있습니다 · 사망하면 <b>{sec}초</b> 뒤 부활";
            }
            GUI.Label(new Rect(r.x, r.y + UiKit.Px(74), w, UiKit.Px(26)), line, UiKit.Sized(UiKit.LabelCenter, 16));
        }

        /// <summary>v8 전쟁 결과 (18.5): 승리 진영·MVP·초기화까지 남은 초</summary>
        void DrawWarResult()
        {
            if (WarSession.WarStateValue != 1 || WarSession.LastResult == null) return;
            var res = WarSession.LastResult.Value;
            var net = NetworkManager.Instance;
            int sec = net != null ? Mathf.Max(0, Mathf.CeilToInt((float)((WarSession.StateEndMs - net.EstServerNow) / 1000.0))) : 0;
            var stats = WarSession.Stats;
            float w = UiKit.Px(stats != null ? 760 : 560), h = UiKit.Px(stats != null ? 470 : 230);
            var r = new Rect((Screen.width - w) / 2, Screen.height * (stats != null ? 0.12f : 0.22f), w, h);
            UiKit.Panel(r, 0.85f);
            var wc = GameSession.TeamColor(res.Winner);
            Border(r, UiKit.Px(3), wc);
            bool win = res.Winner == GameSession.MyTeam;
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(16), w, UiKit.Px(50)), $"<b>{GameSession.TeamName(res.Winner)} 승리</b>", UiKit.Sized(UiKit.LabelCenter, 36), wc);
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(70), w, UiKit.Px(28)), win ? "승리했습니다!" : "패배했습니다", UiKit.Sized(UiKit.LabelCenter, 20));
            var st = UiKit.Sized(UiKit.LabelCenter, 17);
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(110), w, UiKit.Px(26)),
                $"MVP  <color=#{ColorUtility.ToHtmlStringRGB(GameSession.TeamColor(GameSession.TeamL))}>{res.MvpLName} ({res.MvpLScore})</color>   ·   <color=#{ColorUtility.ToHtmlStringRGB(GameSession.TeamColor(GameSession.TeamR))}>{res.MvpRName} ({res.MvpRScore})</color>", st);
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(146), w, UiKit.Px(26)), $"전쟁 시간 {res.DurationSec / 60}분 {res.DurationSec % 60}초", st, new Color(1, 1, 1, 0.75f));
            if (stats != null)
            {
                // v10 (20.7): 진영별 킬·점령, 피해량 상위 5명, 내 기록
                var row = UiKit.Sized(UiKit.Label, 14);
                var head = UiKit.Sized(UiKit.LabelCenter, 17);
                float colW = (w - UiKit.Px(48)) / 2f, y0 = r.y + UiKit.Px(184);
                for (int k = 0; k < 2; k++)
                {
                    byte team = (byte)k;
                    float cx = r.x + UiKit.Px(16) + k * (colW + UiKit.Px(16));
                    var tc = GameSession.TeamColor(team);
                    UiKit.Panel(new Rect(cx, y0, colW, UiKit.Px(196)), 0.4f);
                    UiKit.ShadowLabel(new Rect(cx, y0 + UiKit.Px(6), colW, UiKit.Px(22)),
                        $"<b>{GameSession.TeamName(team)}</b>   킬 {stats.Kills[k]}  ·  점령 {stats.Captures[k]}", head, tc);
                    GUI.Label(new Rect(cx + UiKit.Px(10), y0 + UiKit.Px(34), colW, UiKit.Px(18)), "<color=#aaaaaa>피해량 순위          킬   점령   피해</color>", row);
                    var list = stats.Top[k];
                    for (int i = 0; i < list.Count; i++)
                    {
                        var e = list[i];
                        float ry = y0 + UiKit.Px(56) + i * UiKit.Px(26);
                        GUI.Label(new Rect(cx + UiKit.Px(10), ry, colW * 0.55f, UiKit.Px(22)), $"{i + 1}. {e.Name}", row);
                        GUI.Label(new Rect(cx + colW * 0.55f, ry, colW * 0.45f, UiKit.Px(22)), $"{e.Kills,4}   {e.Caps,4}   {e.Damage,6}", row);
                    }
                }
                UiKit.ShadowLabel(new Rect(r.x, y0 + UiKit.Px(204), w, UiKit.Px(24)),
                    $"내 기록   킬 <b>{stats.MyKills}</b>   ·   점령 기여 <b>{stats.MyCaps}</b>   ·   가한 피해 <b>{stats.MyDamage}</b>", UiKit.Sized(UiKit.LabelCenter, 17), new Color(1f, 0.95f, 0.7f));
            }
            UiKit.ShadowLabel(new Rect(r.x, r.yMax - UiKit.Px(34), w, UiKit.Px(26)), $"{sec}초 뒤 영토를 초기화하고 전원 본진에서 다시 시작합니다", st, new Color(1f, 0.9f, 0.6f));
        }

        /// <summary>상단 가운데(접속 인원 아래): 에어드랍 공지 6초</summary>
        void DrawAirdropNotice()
        {
            var cm = _gc.Containers;
            if (cm == null || string.IsNullOrEmpty(cm.LastNotice.Text)) return;
            float age = Time.time - cm.LastNotice.Time;
            if (age > 6f) return;
            float a = Mathf.Clamp01((6f - age) / 0.6f);
            float w = UiKit.Px(460), h = UiKit.Px(46);
            var r = new Rect((Screen.width - w) * 0.5f, UiKit.Px(54), w, h);
            UiKit.Rect(r, new Color(0.55f, 0.25f, 0.02f, 0.78f * a));
            UiKit.Rect(new Rect(r.x, r.yMax - UiKit.Px(3), r.width, UiKit.Px(3)), new Color(1f, 0.85f, 0.2f, a));
            UiKit.ShadowLabel(r, $"<b>{cm.LastNotice.Text}</b>", UiKit.Sized(UiKit.LabelCenter, 22), new Color(1f, 0.95f, 0.7f, a));
        }

        void DrawMapWarning()
        {
            bool floorOk = GameSession.FloorHash == 0 || ObstacleMap.FloorHash == GameSession.FloorHash;     // v13 바닥 높이 (24장)
            if (ObstacleMap.Hash == GameSession.MapHash && floorOk) return;
            var style = UiKit.Sized(UiKit.LabelCenter, 16);
            if (ObstacleMap.Hash == GameSession.MapHash)
            {
                UiKit.ShadowLabel(new Rect(0, UiKit.Px(106), Screen.width, UiKit.Px(24)),
                    $"바닥 높이 데이터가 서버와 다릅니다 (서버 0x{GameSession.FloorHash:X8} / 클라 0x{ObstacleMap.FloorHash:X8}) — Blockov/Map v11/Apply to TestArena로 다시 적용하세요",
                    style, new Color(1f, 0.45f, 0.4f));
                return;
            }
            UiKit.ShadowLabel(new Rect(0, UiKit.Px(106), Screen.width, UiKit.Px(24)),
                $"맵 데이터가 서버와 다릅니다 (서버 0x{GameSession.MapHash:X8} / 클라 0x{ObstacleMap.Hash:X8}) — Blockov/Map 도구로 BMP를 다시 가져오세요",
                style, new Color(1f, 0.45f, 0.4f));
        }

        ////////////////////////////////////////////////////////////////
        // 2026-12-12 카툰 HUD (레퍼런스 화면 기준): 좌상단 생존·처치 알약 / 상단 나침반 / 우상단 미니맵 + 자기장 타이머
        //  하단 가운데 HP 바 / 우하단 무기 카드(1 주무기 · 2 보조무기 · 3 투척 · 4 회복) / 좌하단 파티 카드(PartyManager)
        ////////////////////////////////////////////////////////////////
        /// <summary>상단 알약 줄 아래 (킬 피드 시작)</summary>
        public static float TopPillsBottom => UiKit.Px(38 + 50);
        /// <summary>나침반 아래 (상단 가운데 안내 배너 시작)</summary>
        public static float CompassBottom => UiKit.Px(14 + 40);

        static float s_cardsTop, s_cardsLeft;
        static bool s_showControls;
        static bool s_controlsLoaded;

        void DrawTopPills()
        {
            float x = UiKit.Px(16), y = UiKit.Px(38), h = UiKit.Px(50);
            if (GameSession.IsBR)
            {
                x = Pill(x, y, h, BrSession.Alive.ToString(), "생존");
                Pill(x, y, h, GameSession.Kills.ToString(), "처치");
            }
            else if (GameSession.Practice) Pill(x, y, h, "연습장", "");
            else
            {
                x = Pill(x, y, h, GameSession.Score.ToString(), "점수");
                Pill(x, y, h, GameSession.Kills.ToString(), "처치");
            }

            // 디버그: 좌표·거점·시계 (왼쪽 맨 아래, 흐리게)
            var p = _gc.LocalView.PosXZ;
            var dbg = UiKit.Sized(UiKit.Label, 12);
            dbg.normal.textColor = new Color(1, 1, 1, 0.45f);
            var net = NetworkManager.Instance;
            string clock = net != null ? $"offset {net.Clock.OffsetMs:0}ms" : "";
            GUI.Label(new Rect(UiKit.Px(14), Screen.height - UiKit.Px(20), UiKit.Px(600), UiKit.Px(18)),
                $"#{GameSession.MyPlayerId} {GameSession.MyName}  ({p.x:0.0}, {p.y:0.0})  {GameSession.RegionLabelAt(p)}  {clock}  zoom {(_gc.Rig ? _gc.Rig.Zoom : 0):0}", dbg);
        }

        /// <summary>크림색 알약: 큰 숫자 + 설명. 다음 알약의 x를 돌려준다</summary>
        static float Pill(float x, float y, float h, string num, string label)
        {
            var ns = UiKit.InkStyle(num.Length > 3 ? 24 : 30, TextAnchor.MiddleLeft);
            var ls = UiKit.InkStyle(20, TextAnchor.MiddleLeft);
            float nw = ns.CalcSize(new GUIContent(num)).x, lw = label.Length > 0 ? ls.CalcSize(new GUIContent(label)).x : 0f;
            float pad = UiKit.Px(16), gap = label.Length > 0 ? UiKit.Px(6) : 0f;
            float w = pad * 2 + nw + gap + lw;
            UiKit.Card(new Rect(x, y, w, h), h * 0.4f);
            GUI.Label(new Rect(x + pad, y - UiKit.Px(1), nw + 4, h), num, ns);
            if (lw > 0) GUI.Label(new Rect(x + pad + nw + gap, y + UiKit.Px(3), lw + 4, h), label, ls);
            return x + w + UiKit.Px(10);
        }

        static readonly string[] s_compassNames = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

        /// <summary>상단 가운데 나침반: 카메라가 보는 방향. 생존전이면 다음 안전지대(파랑), 파티원(연두) 방향 점</summary>
        void DrawCompass(Camera cam)
        {
            if (cam == null || _gc.ShowMinimap) return;
            float w = UiKit.Px(560), h = UiKit.Px(40);
            var r = new Rect((Screen.width - w) * 0.5f, UiKit.Px(14), w, h);
            UiKit.Round(r, new Color(0.08f, 0.08f, 0.08f, 0.42f), h * 0.5f);
            float yaw = cam.transform.eulerAngles.y;
            const float span = 120f;
            float half = span * 0.5f;
            float pxPerDeg = (w - h) / span;
            float cx = r.center.x;
            var lab = UiKit.Sized(UiKit.LabelCenter, 18);
            lab.fontStyle = FontStyle.Bold;
            var me = _gc.LocalView.PosXZ;

            for (int a = 0; a < 360; a += 15)
            {
                float d = Mathf.DeltaAngle(yaw, a);
                if (Mathf.Abs(d) > half) continue;
                float x = cx + d * pxPerDeg;
                float alpha = Mathf.Clamp01((half - Mathf.Abs(d)) / 14f);
                if (a % 45 == 0)
                {
                    string n = s_compassNames[a / 45];
                    var c = a == 0 ? new Color(1f, 0.85f, 0.3f, alpha) : new Color(1, 1, 1, alpha);
                    UiKit.ShadowLabel(new Rect(x - UiKit.Px(30), r.y, UiKit.Px(60), h), n, lab, c);
                }
                else
                {
                    float th = UiKit.Px(a % 15 == 0 ? 9 : 6);
                    UiKit.Rect(new Rect(x - 1, r.y + (h - th) * 0.5f, 2, th), new Color(1, 1, 1, 0.75f * alpha));
                }
            }

            void Marker(Vector2 world, Color col)
            {
                var dv = world - me;
                if (dv.sqrMagnitude < 1f) return;
                float bearing = Mathf.Atan2(dv.x, dv.y) * Mathf.Rad2Deg;
                float d = Mathf.Clamp(Mathf.DeltaAngle(yaw, bearing), -half, half);
                var p = new Vector2(cx + d * pxPerDeg, r.yMax - UiKit.Px(7));
                UiKit.Circle(p, UiKit.Px(6), UiKit.Ink);
                UiKit.Circle(p, UiKit.Px(4.5f), col);
            }
            if (_gc.Br != null && BrSession.ZoneActive && BrSession.Phase != BrSession.PhaseLobby && !BrSession.InPlane)
                Marker(BrSession.ZoneN, new Color(0.45f, 0.75f, 1f));
            if (_gc.Party != null)
                foreach (var m in _gc.Party.Members)
                    if (m.Id != GameSession.MyPlayerId && m.HasPos && m.InWorld) Marker(m.Pos, GameSession.ColorParty);

            // 가운데 표시 (아래를 가리키는 흰 세모)
            if (s_triFill == null) { s_triFill = Triangle(true); s_triOutline = Triangle(false); }
            float ts = UiKit.Px(16);
            var tp = new Vector2(cx, r.y - UiKit.Px(2));
            var old = GUI.matrix;
            GUIUtility.RotateAroundPivot(90f, tp);
            GUI.DrawTexture(new Rect(tp.x - ts / 2, tp.y - ts / 2, ts, ts), s_triFill);
            GUI.matrix = old;
        }

        const float CornerMapView = 180f;      // 미니맵이 보여 주는 넓이 (m)
        float _cornerMapBottom;

        /// <summary>우상단 미니맵 (북쪽 위, 내 위치 = 노란 화살표). 생존전은 자기장 원·비행 경로, 진영전은 거점 영토 색</summary>
        void DrawCornerMap(Camera cam)
        {
            if (_minimap == null) _minimap = ObstacleMap.BuildMinimap(ObstacleMap.SizeX, ObstacleMap.SizeZ);
            float size = UiKit.Px(230), m = UiKit.Px(16);
            var frame = new Rect(Screen.width - size - m, m, size, size);
            UiKit.Card(frame, UiKit.Px(22), null, null, Mathf.Max(2f, UiKit.Px(3)));
            float inset = UiKit.Px(8);
            var r = new Rect(frame.x + inset, frame.y + inset, frame.width - inset * 2, frame.height - inset * 2);
            float view = CornerMapView;
            var me = _gc.LocalView.PosXZ;
            var c = new Vector2(Mathf.Clamp(me.x, view / 2, WorldW - view / 2), Mathf.Clamp(me.y, view / 2, WorldH - view / 2));
            float minX = c.x - view / 2, minZ = c.y - view / 2;
            GUI.DrawTextureWithTexCoords(r, _minimap, new Rect(minX / WorldW, minZ / WorldH, view / WorldW, view / WorldH), false);
            Vector2 ToL(Vector2 w) => new Vector2((w.x - minX) / view * r.width, r.height - (w.y - minZ) / view * r.height);

            GUI.BeginClip(r);
            if (_gc.Br == null && WarSession.Known)
            {
                PaintTerritory();
                GUI.DrawTextureWithTexCoords(new Rect(0, 0, r.width, r.height), _mapTerr.Texture,
                    new Rect(minX / (_mapTerr.W * _mapTerr.Cell), minZ / (_mapTerr.H * _mapTerr.Cell), view / (_mapTerr.W * _mapTerr.Cell), view / (_mapTerr.H * _mapTerr.Cell)), true);
            }
            if (_gc.Br != null) _gc.Br.DrawMapOverlay(ToL, r.width / view);
            if (_gc.Party != null)
                foreach (var pm in _gc.Party.Members)
                {
                    if (pm.Id == GameSession.MyPlayerId || !pm.HasPos || !pm.InWorld) continue;
                    var p = ToL(pm.Pos);
                    UiKit.Circle(p, UiKit.Px(6), UiKit.Ink);
                    UiKit.Circle(p, UiKit.Px(4.5f), pm.Alive ? GameSession.ColorParty : new Color(1f, 0.6f, 0.2f));
                }
            GUI.EndClip();

            // 내 위치: 노란 화살표 (조준 방향)
            if (s_triFill == null) { s_triFill = Triangle(true); s_triOutline = Triangle(false); }
            var mp = ToL(me) + new Vector2(r.x, r.y);
            float aim = _gc.LocalView.AimAngle;
            var old = GUI.matrix;
            var oldC = GUI.color;
            GUIUtility.RotateAroundPivot(-aim, mp);
            float s1 = UiKit.Px(24), s2 = UiKit.Px(17);
            GUI.color = UiKit.Ink;
            GUI.DrawTexture(new Rect(mp.x - s1 / 2, mp.y - s1 / 2, s1, s1), s_triFill);
            GUI.color = UiKit.Gold;
            GUI.DrawTexture(new Rect(mp.x - s2 / 2 + UiKit.Px(1), mp.y - s2 / 2, s2, s2), s_triFill);
            GUI.matrix = old;
            GUI.color = oldC;

            // 북쪽 표시
            var np = new Vector2(frame.center.x, frame.y + UiKit.Px(2));
            UiKit.Circle(np, UiKit.Px(11), UiKit.Ink);
            UiKit.Circle(np, UiKit.Px(9), UiKit.Cream);
            GUI.Label(new Rect(np.x - UiKit.Px(10), np.y - UiKit.Px(11), UiKit.Px(20), UiKit.Px(22)), "N", UiKit.InkStyle(12));

            // 아래 알약: 생존전 = 자기장 타이머(노랑), 진영전 = 지금 거점 이름
            float py = frame.yMax + UiKit.Px(10), ph = UiKit.Px(42);
            _cornerMapBottom = frame.yMax;
            string text = null;
            Color fill = UiKit.Gold;
            if (_gc.Br != null)
            {
                var net = NetworkManager.Instance;
                double now = net != null ? net.EstServerNow : 0;
                if (BrSession.ZoneActive && BrSession.Phase != BrSession.PhaseLobby && BrSession.Phase != BrSession.PhaseEnd)
                {
                    if (now < BrSession.ShrinkStartMs) text = $"구역 축소  {Clock(BrSession.SecondsUntil(BrSession.ShrinkStartMs))}";
                    else if (now < BrSession.ShrinkEndMs) { text = $"축소 중  {Clock(BrSession.SecondsUntil(BrSession.ShrinkEndMs))}"; fill = new Color(0.55f, 0.8f, 1f); }
                    else text = $"자기장 {BrSession.Stage + 1}단계";
                }
            }
            else if (!GameSession.Practice)
            {
                text = GameSession.RegionLabelAt(me);
                fill = UiKit.Cream;
            }
            if (!string.IsNullOrEmpty(text))
            {
                var pr = new Rect(frame.x, py, frame.width, ph);
                UiKit.Card(pr, ph * 0.5f, fill);
                GUI.Label(pr, text, UiKit.InkStyle(20));
                _cornerMapBottom = pr.yMax;
            }
        }

        static string Clock(int sec) => $"{sec / 60:00}:{sec % 60:00}";

        void PaintTerritory()
        {
            if (_mapTerr == null) _mapTerr = new TerritoryTexture(2f);
            if (Time.unscaledTime < _mapTerrNext) return;
            _mapTerrNext = Time.unscaledTime + 0.1f;
            float blink = 0.5f + 0.5f * Mathf.Sin(Time.time * 5f);
            var fill = new Color[WarSession.Regions];
            for (int reg = 0; reg < WarSession.Regions; reg++)
            {
                var c = GameSession.TeamColor(WarSession.Owner[reg]);
                c.a = WarSession.IsBase(reg) ? 0.32f : 0.2f;
                if (WarSession.CapturableBy(GameSession.MyTeam, reg)) c.a += 0.12f * blink;
                if ((WarSession.State[reg].Flags & WarSession.FlagIsolated) != 0) c = Color.Lerp(c, new Color(0, 0, 0, c.a + 0.15f), 0.4f);
                fill[reg] = c;
            }
            _mapTerr.Paint(fill, new Color(1f, 1f, 1f, 0.9f), new Color(1f, 1f, 1f, 0.25f));
        }

        /// <summary>하단 가운데 HP 바: 큰 숫자 + 민트 게이지 | 들고 있는 것 + 쿨타임</summary>
        void DrawHealthBar()
        {
            var v = _gc.LocalView;
            float w = UiKit.Px(560), h = UiKit.Px(64);
            float x = (Screen.width - w) * 0.5f;
            if (!TouchControls.Active && s_cardsLeft > 0 && x + w > s_cardsLeft - UiKit.Px(12)) x = Mathf.Max(UiKit.Px(12), s_cardsLeft - UiKit.Px(12) - w);
            var r = new Rect(x, Screen.height - h - UiKit.Px(26), w, h);
            UiKit.Card(r, h * 0.5f);
            int hp = GameSession.Hp;
            float t = v.MaxHp > 0 ? (float)hp / v.MaxHp : 0;
            bool low = t <= 0.25f;
            var numCol = low ? UiKit.Danger : UiKit.Ink;
            var ns = UiKit.InkStyle(34, TextAnchor.MiddleCenter);
            var oldTc = ns.normal.textColor;
            ns.normal.textColor = numCol;
            GUI.Label(new Rect(r.x + UiKit.Px(14), r.y - UiKit.Px(1), UiKit.Px(84), h), hp.ToString(), ns);
            ns.normal.textColor = oldTc;

            float rightW = UiKit.Px(150);
            var bar = new Rect(r.x + UiKit.Px(104), r.y + (h - UiKit.Px(24)) * 0.5f, w - UiKit.Px(104) - rightW - UiKit.Px(22), UiKit.Px(24));
            Color col = t > 0.5f ? UiKit.Mint : t > 0.25f ? UiKit.Gold : Color.Lerp(UiKit.Danger, Color.white, 0.25f * (0.5f + 0.5f * Mathf.Sin(Time.time * 8f)));
            UiKit.PillBar(bar, t, col, UiKit.Track);
            UiKit.Rect(new Rect(r.xMax - rightW - UiKit.Px(6), r.y + UiKit.Px(14), Mathf.Max(2f, UiKit.Px(3)), h - UiKit.Px(28)), UiKit.InkSoft);

            // 오른쪽: 지금 손에 든 것 + 쿨타임
            var lp = _gc.Local;
            string name, sub;
            if (lp != null && lp.GrenadeMode) { name = GameSession.ThrowWeapon != null ? GameSession.WeaponName(GameSession.ThrowWeapon.Id) : "수류탄"; sub = $"남은 {GameSession.Grenades}개"; }
            else
            {
                byte wid = GameSession.Equipped == GameSession.SlotSpecial ? GameSession.SpecialWeaponId : GameSession.PistolWeaponId;
                name = wid == 0 ? "-" : GameSession.WeaponName(wid);
                int si = GameSession.Equipped == GameSession.SlotSpecial ? 0 : 1;
                float left = lp != null ? lp.CooldownLeft(si) : 0f;
                sub = left >= 0.05f ? $"쿨타임 {left:0.0}s" : "발사 준비";
            }
            var nr = new Rect(r.xMax - rightW, r.y + UiKit.Px(9), rightW - UiKit.Px(14), UiKit.Px(28));
            GUI.Label(nr, name, UiKit.InkStyle(name.Length > 6 ? 16 : 20));
            var ss = UiKit.InkStyle(13, TextAnchor.MiddleCenter, false);
            var o2 = ss.normal.textColor; ss.normal.textColor = UiKit.InkSoft;
            GUI.Label(new Rect(nr.x, nr.yMax, nr.width, UiKit.Px(18)), sub, ss);
            ss.normal.textColor = o2;

            // 붕대 사용 게이지 (HP 바 위)
            float bandage = lp != null ? lp.BandageProgress : -1f;
            if (bandage >= 0)
            {
                float bw = UiKit.Px(300), bh = UiKit.Px(14);
                var br = new Rect(r.center.x - bw * 0.5f, r.y - UiKit.Px(30), bw, bh);
                UiKit.RoundPanel(new Rect(br.x - 3, br.y - 3, br.width + 6, br.height + 6), UiKit.Track, UiKit.Ink, (bh + 6) * 0.5f, 2f);
                UiKit.PillBar(br, bandage, UiKit.Mint, UiKit.Track);
                UiKit.OutlineLabel(new Rect(br.x - UiKit.Px(100), br.y - UiKit.Px(24), bw + UiKit.Px(200), UiKit.Px(20)), "붕대 사용 중 · 이동 속도 절반 (사격·구르기·전환 시 취소)", UiKit.Sized(UiKit.LabelCenter, 13), Color.white);
            }
        }

        /// <summary>우하단 무기 카드 4장 (1 주무기 · 2 보조무기 · 3 투척 · 4 회복). 고른 카드는 민트 테두리로 살짝 들림, 쿨타임은 위에서부터 어둡게</summary>
        void DrawWeaponCards()
        {
            float cw = UiKit.Px(124), ch = UiKit.Px(112), gap = UiKit.Px(10);
            float total = cw * 4 + gap * 3;
            float x0, y;
            if (TouchControls.Active) { x0 = (Screen.width - total) * 0.5f; y = Screen.height - UiKit.Px(26 + 64 + 46) - ch; }
            else { x0 = Screen.width - total - UiKit.Px(16); y = Screen.height - ch - UiKit.Px(26); }
            s_cardsLeft = TouchControls.Active ? 0 : x0;
            s_cardsTop = y;

            var lp = _gc.Local;
            bool gm = lp != null && lp.GrenadeMode;
            float bandage = lp != null ? lp.BandageProgress : -1f;
            byte sid = GameSession.SpecialWeaponId;
            string[] caps = { "주무기", "보조무기", "투척", "회복" };

            for (int i = 0; i < 4; i++)
            {
                int key = i + 1;
                bool selected, empty;
                string title, detail, badge = null;
                switch (i)
                {
                    case 0:
                        selected = GameSession.Equipped == GameSession.SlotSpecial && !gm; empty = sid == 0;
                        title = sid == 0 ? "빈 슬롯" : GameSession.WeaponName(sid);
                        detail = sid == 0 ? "진열대 F" : (GameSession.Weapons.TryGetValue(sid, out var w1) ? ShortSub(w1) : "");
                        break;
                    case 1:
                        selected = GameSession.Equipped == GameSession.SlotPistol && !gm; empty = false;
                        title = GameSession.WeaponName(GameSession.PistolWeaponId);
                        detail = GameSession.Weapons.TryGetValue(GameSession.PistolWeaponId, out var w2) ? ShortSub(w2) : "";
                        break;
                    case 2:
                        selected = gm; empty = GameSession.ThrowWeapon == null || GameSession.Grenades == 0;
                        title = GameSession.ThrowWeapon != null ? GameSession.WeaponName(GameSession.ThrowWeapon.Id) : "수류탄";
                        detail = gm ? "누르고 떼서 투척" : "";
                        badge = GameSession.Grenades.ToString();
                        break;
                    default:
                        selected = bandage >= 0; empty = GameSession.Bandages == 0;
                        title = "붕대";
                        detail = bandage >= 0 ? $"{(1f - bandage) * GameSession.BandageSeconds:0.0}s" : $"+{GameSession.BandageHeal} HP";
                        badge = GameSession.Bandages.ToString();
                        break;
                }
                float lift = selected ? UiKit.Px(6) : 0f;
                var r = new Rect(x0 + i * (cw + gap), y - lift, cw, ch);
                float rad = UiKit.Px(18);
                if (selected)
                {
                    float g = UiKit.Px(5);
                    UiKit.Round(new Rect(r.x - g, r.y - g, r.width + g * 2, r.height + g * 2), new Color(UiKit.Mint.r, UiKit.Mint.g, UiKit.Mint.b, 0.45f), rad + g);
                }
                UiKit.Card(r, rad, selected ? UiKit.Cream : UiKit.CreamDim, selected ? UiKit.MintDark : UiKit.Ink, selected ? Mathf.Max(3f, UiKit.Px(4)) : Mathf.Max(2f, UiKit.Px(2.5f)));

                // 이름 (아이콘 자리)
                var ts = UiKit.InkStyle(title.Length > 4 ? 17 : 21);
                var tc = ts.normal.textColor;
                ts.normal.textColor = empty ? UiKit.InkSoft : UiKit.Ink;
                GUI.Label(new Rect(r.x, r.y + UiKit.Px(14), r.width, UiKit.Px(30)), title, ts);
                ts.normal.textColor = tc;
                if (!string.IsNullOrEmpty(detail))
                {
                    var ds = UiKit.InkStyle(12, TextAnchor.MiddleCenter, false);
                    var dc = ds.normal.textColor; ds.normal.textColor = UiKit.InkSoft;
                    GUI.Label(new Rect(r.x, r.y + UiKit.Px(44), r.width, UiKit.Px(18)), detail, ds);
                    ds.normal.textColor = dc;
                }
                // 구분선 + 아랫줄: (번호) 이름
                UiKit.Rect(new Rect(r.x + UiKit.Px(12), r.yMax - UiKit.Px(38), r.width - UiKit.Px(24), Mathf.Max(1f, UiKit.Px(1.5f))), new Color(0, 0, 0, 0.12f));
                var cs = UiKit.InkStyle(15, TextAnchor.MiddleLeft);
                float capW = cs.CalcSize(new GUIContent(caps[i])).x;
                float kr = UiKit.Px(11), rowW = kr * 2 + UiKit.Px(6) + capW;
                float rx = r.center.x - rowW * 0.5f, ry = r.yMax - UiKit.Px(19);
                UiKit.Circle(new Vector2(rx + kr, ry), kr, UiKit.Ink);
                UiKit.Circle(new Vector2(rx + kr, ry), kr - Mathf.Max(1.5f, UiKit.Px(2)), UiKit.Cream);
                GUI.Label(new Rect(rx, ry - kr, kr * 2, kr * 2), key.ToString(), UiKit.InkStyle(12));
                GUI.Label(new Rect(rx + kr * 2 + UiKit.Px(6), ry - UiKit.Px(12), capW + 4, UiKit.Px(24)), caps[i], cs);

                // 개수 뱃지
                if (badge != null)
                {
                    var bc = new Vector2(r.xMax - UiKit.Px(14), r.y + UiKit.Px(14));
                    UiKit.Circle(bc, UiKit.Px(12), empty ? UiKit.InkSoft : UiKit.Ink);
                    GUI.Label(new Rect(bc.x - UiKit.Px(12), bc.y - UiKit.Px(12), UiKit.Px(24), UiKit.Px(24)), $"<color=#ffffff>{badge}</color>", UiKit.InkStyle(13));
                }
                // 붕대 사용 중: 아래에서부터 민트
                if (i == 3 && bandage >= 0)
                {
                    float fh = (r.height - 8) * bandage;
                    UiKit.Round(new Rect(r.x + 4, r.yMax - 4 - fh, r.width - 8, fh), new Color(UiKit.Mint.r, UiKit.Mint.g, UiKit.Mint.b, 0.35f), rad - 4);
                }
                // 쿨타임: 남은 만큼 위에서부터 어둡게 + 남은 초
                if ((i == 0 && sid != 0) || i == 1)
                {
                    float left01 = lp != null ? lp.CooldownLeft01(i) : 0f;
                    if (left01 > 0f)
                    {
                        UiKit.Round(new Rect(r.x + 4, r.y + 4, r.width - 8, (r.height - 8) * left01), new Color(0f, 0f, 0f, 0.4f), rad - 4);
                        float left = lp.CooldownLeft(i);
                        if (left >= 0.3f)
                            UiKit.OutlineLabel(new Rect(r.x, r.y + UiKit.Px(14), r.width, UiKit.Px(30)), $"{left:0.0}s", UiKit.InkStyle(22), Color.white);
                    }
                }
            }

            // 조작법 안내 (H로 켜고 끔)
            if (!TouchControls.Active)
            {
                if (s_showControls) DrawControls();
                else
                {
                    var hs = UiKit.InkStyle(13);
                    string ht = "H  조작법";
                    float hw = hs.CalcSize(new GUIContent(ht)).x + UiKit.Px(24), hh = UiKit.Px(28);
                    var hr = new Rect(x0 + total - hw, y - UiKit.Px(12) - hh - UiKit.Px(6), hw, hh);
                    UiKit.Card(hr, hh * 0.5f, null, null, 2f);
                    GUI.Label(hr, ht, hs);
                }
            }
        }

        static string ShortSub(WeaponDef w) => w.SpinUpMs > 0 ? $"쿨 {w.FireIntervalMs / 1000f:0.0#}s · 정지" : $"쿨 {w.FireIntervalMs / 1000f:0.0#}s";

        static void ToggleControlsKey()
        {
            if (!s_controlsLoaded) { s_controlsLoaded = true; s_showControls = PlayerPrefs.GetInt("hud_controls", 0) == 1; }
#if ENABLE_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null && kb.hKey.wasPressedThisFrame && !WebTextInput.IsOpen)
            {
                s_showControls = !s_showControls;
                PlayerPrefs.SetInt("hud_controls", s_showControls ? 1 : 0);
            }
#endif
        }

        /// <summary>무기 슬롯 아랫줄: 쿨타임 (기관총은 사격 중 이동 불가)</summary>
        static string WeaponSub(WeaponDef w) => w.SpinUpMs > 0 ? $"쿨 {w.FireIntervalMs / 1000f:0.0#}초 · 사격 중 정지" : $"쿨타임 {w.FireIntervalMs / 1000f:0.0#}초";

        static void Border(Rect r, float t, Color c)
        {
            UiKit.Rect(new Rect(r.x, r.y, r.width, t), c);
            UiKit.Rect(new Rect(r.x, r.yMax - t, r.width, t), c);
            UiKit.Rect(new Rect(r.x, r.y, t, r.height), c);
            UiKit.Rect(new Rect(r.xMax - t, r.y, t, r.height), c);
        }

        /// <summary>원형 게이지: 원 둘레의 점 N개, 12시부터 시계 방향으로 t만큼 채움</summary>
        static void Ring(Vector2 c, float radius, float t, Color fill, Color back, int n = 36)
        {
            float dot = Mathf.Max(3f, radius * 0.2f);
            for (int i = 0; i < n; i++)
            {
                float a = (i + 0.5f) / n * Mathf.PI * 2f;
                var p = new Vector2(c.x + Mathf.Sin(a) * radius, c.y - Mathf.Cos(a) * radius);
                UiKit.Rect(new Rect(p.x - dot / 2, p.y - dot / 2, dot, dot), (i + 0.5f) / n <= t ? fill : back);
            }
        }

        ////////////////////////////////////////////////////////////////
        // 조작법 (19.8): 키캡 + 마우스 그림, 누르는 동안 반투명
        ////////////////////////////////////////////////////////////////
        void DrawControls()
        {
            bool W = false, A = false, S = false, D = false, swap = false, shift = false, space = false, k1 = false, k2 = false, k3 = false, k5 = false, f = false, m = false, e = false;
            bool lmb = false, rmb = false, moved = false, wheel = false;
#if ENABLE_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null)
            {
                W = kb.wKey.isPressed; A = kb.aKey.isPressed; S = kb.sKey.isPressed; D = kb.dKey.isPressed;
                swap = kb.qKey.isPressed; shift = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed; space = kb.spaceKey.isPressed;
                e = kb.eKey.isPressed; k5 = kb.digit3Key.isPressed;     // 2026-12-10: 3 수류탄 · 4 붕대
                k1 = kb.digit1Key.isPressed; k2 = kb.digit2Key.isPressed; k3 = kb.digit4Key.isPressed;
                f = kb.fKey.isPressed; m = kb.mKey.isPressed;
            }
            var mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse != null)
            {
                lmb = mouse.leftButton.isPressed;
                rmb = mouse.rightButton.isPressed;
                moved = mouse.delta.ReadValue().sqrMagnitude > 0.5f;
                wheel = Mathf.Abs(mouse.scroll.ReadValue().y) > 0.01f;
            }
#endif
            float k = UiKit.Px(34), g = UiKit.Px(4);
            float pw = UiKit.Px(480), ph = UiKit.Px(150);
            var p = new Rect(Screen.width - pw - UiKit.Px(16), s_cardsTop - ph - UiKit.Px(20), pw, ph);
            UiKit.Round(p, new Color(0, 0, 0, 0.45f), UiKit.Px(14));
            var cap = UiKit.Sized(UiKit.LabelCenter, 11);
            float x = p.x + UiKit.Px(10), y = p.y + UiKit.Px(8);

            // 이동 WASD
            Key(new Rect(x + k + g, y, k, k), "W", W);
            Key(new Rect(x, y + k + g, k, k), "A", A);
            Key(new Rect(x + k + g, y + k + g, k, k), "S", S);
            Key(new Rect(x + (k + g) * 2, y + k + g, k, k), "D", D);
            Caption(new Rect(x, y + k * 2 + g * 2, k * 3 + g * 2, UiKit.Px(14)), "이동", cap);

            // Q / Shift / Space (v13: Shift 구르기, Space 점프, 24.1. 2026-12-12: R 재장전 → Q 무기 교체)
            float row3 = y + k * 2 + g * 2 + UiKit.Px(18);
            Key(new Rect(x, row3, UiKit.Px(44), k), "Q", swap);
            Caption(new Rect(x - UiKit.Px(6), row3 + k + 1, UiKit.Px(56), UiKit.Px(14)), "무기 교체", cap);
            var shiftR = new Rect(x + UiKit.Px(44) + g, row3, UiKit.Px(64), k);
            bool canRoll = _gc.Local == null || _gc.Local.CanRoll;
            Key(shiftR, "Shift", shift);
            if (!canRoll) UiKit.Rect(shiftR, new Color(0, 0, 0, 0.45f));
            Caption(new Rect(shiftR.x - UiKit.Px(8), row3 + k + 1, shiftR.width + UiKit.Px(16), UiKit.Px(14)), "구르기 (1칸)", cap);
            var spaceR = new Rect(shiftR.xMax + g, row3, UiKit.Px(84), k);
            bool canJump = _gc.Local == null || _gc.Local.CanJump;
            Key(spaceR, "Space", space);
            if (!canJump) UiKit.Rect(spaceR, new Color(0, 0, 0, 0.45f));
            Caption(new Rect(spaceR.x, row3 + k + 1, spaceR.width, UiKit.Px(14)), "점프", cap);

            // 1 2 3 / F / M
            float x2 = x + (k + g) * 3 + UiKit.Px(14);
            Key(new Rect(x2, y, k, k), "1", k1);
            Key(new Rect(x2 + k + g, y, k, k), "2", k2);
            Key(new Rect(x2 + (k + g) * 2, y, k, k), "3", k5);      // 2026-12-10: 3 수류탄 · 4 붕대
            Key(new Rect(x2 + (k + g) * 3, y, k, k), "4", k3);
            Caption(new Rect(x2, y + k + 1, k * 4 + g * 3, UiKit.Px(14)), "특수무기·권총·수류탄·붕대", cap);
            float y2 = y + k + g + UiKit.Px(14);
            Key(new Rect(x2, y2, k, k), "F", f);
            Caption(new Rect(x2 - UiKit.Px(10), y2 + k + 1, k + UiKit.Px(20), UiKit.Px(14)), "살리기·무기", cap);
            Key(new Rect(x2 + (k + g), y2, k, k), "M", m);
            Caption(new Rect(x2 + (k + g) - UiKit.Px(14), y2 + k + 1, k + UiKit.Px(28), UiKit.Px(14)), "지도", cap);
            Key(new Rect(x2 + (k + g) * 2, y2, k, k), "E", e);
            Caption(new Rect(x2 + (k + g) * 2 - UiKit.Px(14), y2 + k + 1, k + UiKit.Px(28), UiKit.Px(14)), CameraRig.Shoulder ? "쿼터뷰" : (CameraRig.IsScopeWeapon(GameSession.MyWeapon) ? "조준경" : "숄더뷰"), cap);
            // 카메라 줌 [ ]은 디버그용이라 표시하지 않는다 (3.2)

            // 마우스 그림
            float mx = p.xMax - UiKit.Px(150), my = p.y + UiKit.Px(10);
            float mw = UiKit.Px(56), mh = UiKit.Px(84);
            var body = new Rect(mx, my, mw, mh);
            var oldC = GUI.color;
            GUI.color = new Color(1, 1, 1, moved ? 0.35f : 1f);
            UiKit.Rect(body, new Color(0.22f, 0.22f, 0.25f, 0.95f));
            Border(body, UiKit.Px(2), new Color(0.85f, 0.85f, 0.85f));
            UiKit.Rect(new Rect(mx + mw / 2 - 1, my, 2, mh * 0.42f), new Color(0.85f, 0.85f, 0.85f));
            UiKit.Rect(new Rect(mx, my + mh * 0.42f, mw, 2), new Color(0.85f, 0.85f, 0.85f));
            GUI.color = new Color(1, 1, 1, lmb ? 0.35f : 1f);
            UiKit.Rect(new Rect(mx + 2, my + 2, mw / 2 - 3, mh * 0.42f - 2), new Color(0.95f, 0.45f, 0.3f));
            GUI.color = new Color(1, 1, 1, wheel ? 0.35f : 1f);
            UiKit.Rect(new Rect(mx + mw / 2 - UiKit.Px(4), my + UiKit.Px(8), UiKit.Px(8), UiKit.Px(16)), new Color(0.4f, 0.8f, 1f));
            GUI.color = oldC;
            var lab = UiKit.Sized(UiKit.Label, 12);
            float lx = mx + mw + UiKit.Px(8);
            GUI.Label(new Rect(lx, my, UiKit.Px(90), UiKit.Px(18)), "<color=#f08060>좌클릭</color> 사격", lab);
            GUI.Label(new Rect(lx, my + UiKit.Px(20), UiKit.Px(90), UiKit.Px(18)), CameraRig.Shoulder ? "마우스로 시점" : $"<color=#{(rmb ? "ffffff" : "aaaaaa")}>우클릭 끌기</color> 회전", lab);
            GUI.Label(new Rect(lx, my + UiKit.Px(40), UiKit.Px(90), UiKit.Px(18)), "움직여 조준", lab);
            GUI.Label(new Rect(lx, my + UiKit.Px(60), UiKit.Px(90), UiKit.Px(18)), "<color=#bbbbbb>원 안</color> 점령", lab);
        }

        static void Key(Rect r, string label, bool pressed)
        {
            var old = GUI.color;
            GUI.color = new Color(1, 1, 1, pressed ? 0.35f : 1f);
            UiKit.Rect(r, new Color(0.18f, 0.18f, 0.2f, 0.95f));
            UiKit.Rect(new Rect(r.x, r.yMax - UiKit.Px(4), r.width, UiKit.Px(4)), new Color(0.08f, 0.08f, 0.1f, 0.95f));
            Border(r, 1, new Color(0.8f, 0.8f, 0.8f, 0.9f));
            GUI.Label(new Rect(r.x, r.y, r.width, r.height - UiKit.Px(3)), label, UiKit.Sized(UiKit.LabelCenter, label.Length > 1 ? 13 : 16));
            GUI.color = old;
        }

        static void Caption(Rect r, string text, GUIStyle style)
        {
            var old = style.normal.textColor;
            style.normal.textColor = new Color(1, 1, 1, 0.7f);
            GUI.Label(r, text, style);
            style.normal.textColor = old;
        }

        ////////////////////////////////////////////////////////////////
        // 상호작용 · 루팅 창 (19.5)
        ////////////////////////////////////////////////////////////////
        void DrawInteraction(Camera cam)
        {
            var cm = _gc.Containers;
            if (cm == null || cam == null || cm.Target == null || cm.OpenContainer != null) return;
            var t = cm.Target;
            Vector3 sp = cam.WorldToScreenPoint(new Vector3(t.Pos.x, t.Type == ContainerManager.TypeAirdrop ? 1.8f : 1.0f, t.Pos.y));
            if (sp.z < 0) return;
            var c = new Vector2(sp.x, Screen.height - sp.y);
            float rad = UiKit.Px(26);
            if (cm.HoldProgress >= 0)
            {
                UiKit.Rect(new Rect(c.x - rad * 0.7f, c.y - rad * 0.7f, rad * 1.4f, rad * 1.4f), new Color(0, 0, 0, 0.35f));
                Ring(c, rad, cm.HoldProgress, new Color(1f, 0.85f, 0.3f), new Color(1, 1, 1, 0.25f));
                UiKit.ShadowLabel(new Rect(c.x - rad, c.y - rad, rad * 2, rad * 2), $"{cm.HoldProgress * 100:0}%", UiKit.Sized(UiKit.LabelCenter, 13));
            }
            string what = t.Type == ContainerManager.TypeAirdrop ? "에어드랍" : "가방";
            string text = cm.WaitingOpen ? $"{what} 여는 중..." : $"<b>F</b>키를 눌러 열기  <color=#bbbbbb>({what})</color>";
            var r = new Rect(c.x - UiKit.Px(150), c.y + rad + UiKit.Px(6), UiKit.Px(300), UiKit.Px(30));
            UiKit.Panel(new Rect(r.x + UiKit.Px(40), r.y, r.width - UiKit.Px(80), r.height), 0.5f);
            UiKit.ShadowLabel(r, text, UiKit.Sized(UiKit.LabelCenter, 17));
        }

        void DrawLoot()
        {
            var cm = _gc.Containers;
            s_lootVisible = cm != null && cm.OpenContainer != null;
            if (!s_lootVisible) return;
            var info = cm.OpenContainer;
            var c = cm.OpenContents;
            float w = UiKit.Px(380), h = UiKit.Px(250);
            var r = new Rect(Screen.width * 0.5f + UiKit.Px(80), Screen.height * 0.5f - h * 0.5f, w, h);
            if (r.xMax > Screen.width - 4) r.x = Screen.width - 4 - w;
            s_lootRect = r;
            UiKit.Panel(r, 0.82f);
            Border(r, UiKit.Px(2), info.Type == ContainerManager.TypeAirdrop ? new Color(1f, 0.55f, 0.1f) : new Color(0.7f, 0.5f, 0.3f));
            string title = info.Type == ContainerManager.TypeAirdrop ? $"에어드랍  <color=#aaaaaa>{GameSession.RegionLabel(info.SectorX, info.SectorY)}</color>" : "가방";
            GUI.Label(new Rect(r.x + UiKit.Px(14), r.y + UiKit.Px(8), w, UiKit.Px(30)), $"<b>{title}</b>", UiKit.Sized(UiKit.Label, 20));
            if (GUI.Button(new Rect(r.xMax - UiKit.Px(40), r.y + UiKit.Px(8), UiKit.Px(30), UiKit.Px(28)), "X", UiKit.Sized(UiKit.Button, 16)))
                cm.CloseLoot();

            var style = UiKit.Sized(UiKit.Label, 18);
            var btn = UiKit.Sized(UiKit.Button, 17);
            float y = r.y + UiKit.Px(50), rowH = UiKit.Px(52);

            // 특수 무기
            var row1 = new Rect(r.x + UiKit.Px(12), y, w - UiKit.Px(24), rowH - UiKit.Px(6));
            UiKit.Rect(row1, new Color(1, 1, 1, 0.06f));
            string gun;
            if (c.SpecialWeaponId == 0) gun = "<color=#888888>특수 무기 없음</color>";
            else
            {
                GameSession.Weapons.TryGetValue(c.SpecialWeaponId, out var wd);
                gun = $"{GameSession.WeaponName(c.SpecialWeaponId)}  <color=#bbbbbb>내구도 {c.Durability}{(wd != null && wd.Durability > 0 ? " / " + wd.Durability : "")}</color>";
            }
            GUI.Label(new Rect(row1.x + UiKit.Px(10), row1.y, row1.width, row1.height), gun, style);
            GUI.enabled = c.SpecialWeaponId != 0;
            if (GUI.Button(new Rect(row1.xMax - UiKit.Px(90), row1.y + UiKit.Px(6), UiKit.Px(82), row1.height - UiKit.Px(12)), "획득", btn))
                cm.Take(ContainerManager.ItemSpecial);
            GUI.enabled = true;
            y += rowH;

            // 붕대
            var row2 = new Rect(r.x + UiKit.Px(12), y, w - UiKit.Px(24), rowH - UiKit.Px(6));
            UiKit.Rect(row2, new Color(1, 1, 1, 0.06f));
            string band = c.Bandages == 0 ? "<color=#888888>붕대 없음</color>" : $"붕대  x{c.Bandages}  <color=#bbbbbb>(보유 {GameSession.Bandages}/{GameSession.MaxBandages})</color>";
            GUI.Label(new Rect(row2.x + UiKit.Px(10), row2.y, row2.width, row2.height), band, style);
            GUI.enabled = c.Bandages != 0 && GameSession.Bandages < GameSession.MaxBandages;
            if (GUI.Button(new Rect(row2.xMax - UiKit.Px(90), row2.y + UiKit.Px(6), UiKit.Px(82), row2.height - UiKit.Px(12)), "획득", btn))
                cm.Take(ContainerManager.ItemBandage);
            GUI.enabled = true;

            y += rowH;

            // v9 모두 갖기 (19.6): 특수 무기 + 붕대 (총은 1번 슬롯으로 바로 든다)
            bool anyItem = c.SpecialWeaponId != 0 || (c.Bandages != 0 && GameSession.Bandages < GameSession.MaxBandages);
            GUI.enabled = anyItem;
            if (GUI.Button(new Rect(r.x + UiKit.Px(12), y, w - UiKit.Px(24), UiKit.Px(40)), "모두 갖기", btn))
                cm.Take(ContainerManager.ItemAll);
            GUI.enabled = true;

            var hint = UiKit.Sized(UiKit.LabelCenter, 12);
            Caption(new Rect(r.x, r.yMax - UiKit.Px(24), w, UiKit.Px(18)), "특수 무기는 덮어쓰고 바로 듭니다 · 붕대는 최대 5개 · F/Esc 닫기 · 3m 벗어나면 닫힘", hint);
        }

        ////////////////////////////////////////////////////////////////
        // 전체 맵 (M): v11 가로 960 x 세로 480, 거점 영토(가장 가까운 거점)·이름·연결표, 나, 카메라 범위, 에어드랍. 적은 표시하지 않음 (19.8, 20.3, 22.2)
        //  휠 = 1~8배 줌(마우스 지점 고정), 좌클릭 드래그 = 이동. 열 때마다 1배·내 위치 기준
        //  사망 중: 쓸 수 있는 부활 거점(본진 포함)에 마우스를 올리면 강조, 클릭하면 선택 (19.16)
        ////////////////////////////////////////////////////////////////
        const float MapMaxZoom = 8f;
        const float WorldW = ObstacleMap.SizeX, WorldH = ObstacleMap.SizeZ;
        Texture2D _minimap;
        GUIStyle _regionStyle;
        int _regionStyleSize = -1;
        TerritoryTexture _mapTerr;
        float _mapTerrNext;
        float _mapZoom = 1f;
        Vector2 _mapCenter;
        Rect _mapRect;
        bool _mapWasOpen, _mapDragging;
        Vector2 _mapPressAt;

        float MapViewW => WorldW / _mapZoom;
        float MapViewH => WorldH / _mapZoom;

        void ClampMapCenter()
        {
            float hx = MapViewW * 0.5f, hz = MapViewH * 0.5f;
            _mapCenter.x = Mathf.Clamp(_mapCenter.x, hx, WorldW - hx);
            _mapCenter.y = Mathf.Clamp(_mapCenter.y, hz, WorldH - hz);
        }

        // Input System 화면 좌표(아래가 0) → 월드 (x, z)
        Vector2 MapScreenToWorld(Vector2 screen)
        {
            var gui = new Vector2(screen.x, Screen.height - screen.y);
            float vw = MapViewW, vh = MapViewH;
            float minX = _mapCenter.x - vw * 0.5f, minZ = _mapCenter.y - vh * 0.5f;
            return new Vector2(minX + (gui.x - _mapRect.x) / _mapRect.width * vw, minZ + (_mapRect.yMax - gui.y) / _mapRect.height * vh);
        }

        void Update()
        {
            ToggleControlsKey();
            if (_gc == null || !_gc.ShowMinimap || _gc.LocalView == null) { _mapWasOpen = false; _mapDragging = false; return; }
            if (!_mapWasOpen)
            {
                _mapWasOpen = true;
                _mapZoom = 1f;
                _mapCenter = _gc.LocalView.PosXZ;
                ClampMapCenter();
            }
#if ENABLE_INPUT_SYSTEM
            var mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse == null || _mapRect.width <= 0) return;
            var mp = VirtualCursor.Position;
            var gui = new Vector2(mp.x, Screen.height - mp.y);
            bool inside = _mapRect.Contains(gui);

            float scroll = mouse.scroll.ReadValue().y;
            if (inside && Mathf.Abs(scroll) > 0.01f)
            {
                Vector2 before = MapScreenToWorld(mp);
                _mapZoom = Mathf.Clamp(_mapZoom * (scroll > 0 ? 1.25f : 0.8f), 1f, MapMaxZoom);
                // 마우스가 가리키던 지점이 그대로 마우스 아래에 오도록
                float fx = (gui.x - _mapRect.x) / _mapRect.width, fz = (_mapRect.yMax - gui.y) / _mapRect.height;
                _mapCenter = new Vector2(before.x - (fx - 0.5f) * MapViewW, before.y - (fz - 0.5f) * MapViewH);
                ClampMapCenter();
            }

            if (mouse.leftButton.wasPressedThisFrame && inside) { _mapDragging = true; _mapPressAt = mp; }
            if (!mouse.leftButton.isPressed) _mapDragging = false;
            if (_mapDragging)
            {
                var d = mouse.delta.ReadValue();
                float k = MapViewW / _mapRect.width;
                _mapCenter -= new Vector2(d.x * k, d.y * k);
                ClampMapCenter();
            }
#endif
        }

        void DrawMinimap(Camera cam)
        {
            if (_minimap == null) _minimap = ObstacleMap.BuildMinimap(ObstacleMap.SizeX, ObstacleMap.SizeZ);   // 1px = 1m
            if (!_mapWasOpen) { _mapZoom = 1f; _mapCenter = _gc.LocalView.PosXZ; ClampMapCenter(); }
            float band = UiKit.Px(22);
            float aspect = WorldW / WorldH;
            bool deadView = _gc.LocalDead;      // 사망 중이면 아래 사망 창과 겹치지 않게 작게·위로
            float maxH = Screen.height * (deadView ? 0.8f : 0.8f) - UiKit.Px(deadView ? 230 : 40);
            float mw = Mathf.Min(Screen.width * 0.9f, maxH * aspect);
            float mh = mw / aspect;
            float top = deadView ? UiKit.Px(118) : Mathf.Max(UiKit.Px(118), (Screen.height - mh) / 2 + UiKit.Px(16));     // 2026-12-10: 닫기 버튼이 화면 맨 위 60px 안에 들지 않게 (전체화면 브라우저 툴바)
            var r = new Rect((Screen.width - mw) / 2, top, mw, mh);
            _mapRect = r;
            var frame = new Rect(r.x - band - 6, r.y - band - UiKit.Px(36), r.width + band * 2 + 12, r.height + band * 2 + UiKit.Px(42));
            UiKit.Rect(frame, new Color(0, 0, 0, 0.8f));
            bool dead = _gc.LocalDead;
            string help = _gc.Br != null ? "휠 줌 · 드래그 · 파란 원 = 지금 자기장 · 흰 원 = 다음 안전지대 · 노란 점선 = 비행 경로"
                        : dead ? "초록 거점에 마우스를 올리고 클릭해 부활 위치 지정 · 회색은 지금 사용 불가"
                               : "휠 줌 · 드래그 · 원 안에 서 있으면 점령 · 초록 부활 거점 · 연두 파티원 · 주황 에어드랍";
            GUI.Label(new Rect(r.x - band, r.y - band - UiKit.Px(34), r.width + band * 2 - UiKit.Px(50), UiKit.Px(28)),
                $"<b>{(dead && _gc.Br == null ? "부활 위치 지정" : "전체 맵")}</b>  <color=#aaaaaa>({help} · x{_mapZoom:0.0})</color>", UiKit.Sized(UiKit.Label, 16));
            if (GUI.Button(new Rect(frame.xMax - UiKit.Px(40), frame.y + UiKit.Px(6), UiKit.Px(32), UiKit.Px(28)), "X", UiKit.Sized(UiKit.Button, 16)))
                _gc.ShowMinimap = false;

            float vw = MapViewW, vh = MapViewH;
            float minX = _mapCenter.x - vw * 0.5f, minZ = _mapCenter.y - vh * 0.5f;
            GUI.DrawTextureWithTexCoords(r, _minimap, new Rect(minX / WorldW, minZ / WorldH, vw / WorldW, vh / WorldH), false);

            Vector2 ToScreen(Vector2 w) => new Vector2(r.x + (w.x - minX) / vw * r.width, r.yMax - (w.y - minZ) / vh * r.height);
            bool Visible(Vector2 p) => p.x >= r.x - 2 && p.x <= r.xMax + 2 && p.y >= r.y - 2 && p.y <= r.yMax + 2;

            GUI.BeginClip(r);
            Vector2 L(Vector2 p) => new Vector2(p.x - r.x, p.y - r.y);
            DrawWarOverlay(vw, vh, minX, minZ, r);
            if (_gc.Br != null) _gc.Br.DrawMapOverlay(p => L(ToScreen(p)), r.width / vw);     // v14 자기장·비행 경로

            // v11 거점 이름 (22.2): 깃발 아래 큰 글자. 영토 색·경계는 DrawWarOverlay
            float regPx = 120f / vw * r.width;
            int rfs = Mathf.Clamp(Mathf.RoundToInt(regPx * 0.16f), 10, 40);
            if (_regionStyle == null || _regionStyleSize != rfs)
            {
                _regionStyle = new GUIStyle(UiKit.LabelCenter) { fontSize = rfs, fontStyle = FontStyle.Bold, richText = false, clipping = TextClipping.Overflow };
                _regionStyle.normal.textColor = new Color(1f, 1f, 1f, 0.55f);
                _regionStyleSize = rfs;
            }
            if (Event.current.type == EventType.Repaint)
                for (int reg = 0; reg < WarSession.Regions; reg++)
                {
                    var c = L(ToScreen(WarSession.Center(reg)));
                    if (c.x < -200 || c.x > r.width + 200 || c.y < -100 || c.y > r.height + 100) continue;
                    GUI.Label(new Rect(c.x - 100, c.y + UiKit.Px(6), 200, rfs * 1.4f), WarSession.Label(reg), _regionStyle);
                }

            // 카메라가 보는 범위
            if (cam != null && cam.orthographic && !dead)
            {
                float pitch = Mathf.Max(10f, cam.transform.eulerAngles.x);
                float halfH = cam.orthographicSize / Mathf.Sin(pitch * Mathf.Deg2Rad);
                float halfW = cam.orthographicSize * cam.aspect;
                var c = _gc.LocalView.PosXZ;
                var a = L(ToScreen(new Vector2(c.x - halfW, c.y + halfH)));
                var b = L(ToScreen(new Vector2(c.x + halfW, c.y - halfH)));
                var box = new Rect(a.x, a.y, Mathf.Max(2, b.x - a.x), Mathf.Max(2, b.y - a.y));
                var line = new Color(1, 1, 1, 0.6f);
                UiKit.Rect(new Rect(box.x, box.y, box.width, 1), line);
                UiKit.Rect(new Rect(box.x, box.yMax, box.width, 1), line);
                UiKit.Rect(new Rect(box.x, box.y, 1, box.height), line);
                UiKit.Rect(new Rect(box.xMax, box.y, 1, box.height), line);
            }

            // 에어드랍 (정확한 위치)
            if (_gc.Containers != null)
            {
                float blink = 0.6f + 0.4f * Mathf.Sin(Time.time * 6f);
                var lab = UiKit.Sized(UiKit.Label, 13);
                foreach (var ad in _gc.Containers.Airdrops)
                {
                    var sp = ToScreen(ad.Pos);
                    if (!Visible(sp)) continue;
                    var p = L(sp);
                    float s = UiKit.Px(12);
                    UiKit.Rect(new Rect(p.x - s / 2 - 2, p.y - s / 2 - 2, s + 4, s + 4), new Color(1f, 1f, 1f, blink));
                    UiKit.Rect(new Rect(p.x - s / 2, p.y - s / 2, s, s), new Color(1f, 0.5f, 0.08f));
                    UiKit.ShadowLabel(new Rect(p.x + s, p.y - UiKit.Px(10), UiKit.Px(160), UiKit.Px(20)), "에어드랍", lab, new Color(1f, 0.9f, 0.5f));
                }
            }

            // 에어드랍 투하 예정 위치 + 남은 초 (6.4, 클라가 1초 단위로 갱신)
            if (_gc.Containers != null && _gc.Containers.ForecastPositions.Count > 0)
            {
                int sec = _gc.Containers.ForecastRemainingSeconds;
                var lab = UiKit.Sized(UiKit.Label, 13);
                foreach (var fp in _gc.Containers.ForecastPositions)
                {
                    var sp = ToScreen(fp);
                    if (!Visible(sp)) continue;
                    var p = L(sp);
                    Ring(p, UiKit.Px(11), 1f, new Color(1f, 0.55f, 0.1f, 0.95f), new Color(0, 0, 0, 0), 28);
                    UiKit.Rect(new Rect(p.x - 2, p.y - 2, 4, 4), new Color(1f, 0.55f, 0.1f));
                    UiKit.ShadowLabel(new Rect(p.x + UiKit.Px(14), p.y - UiKit.Px(10), UiKit.Px(160), UiKit.Px(20)),
                        $"투하 예정 {sec / 60}:{sec % 60:00}", lab, new Color(1f, 0.8f, 0.45f));
                }
            }

            // 파티원 (3x3 밖이어도 SC_PARTY_POS로, 18.9). 빈사는 주황, 사망은 회색
            if (_gc.Party != null)
            {
                var lab = UiKit.Sized(UiKit.Label, 13);
                foreach (var m in _gc.Party.Members)
                {
                    if (m.Id == GameSession.MyPlayerId || !m.HasPos) continue;
                    var sp = ToScreen(m.Pos);
                    if (!Visible(sp)) continue;
                    var p = L(sp);
                    var col = m.Alive ? GameSession.ColorParty : m.State == PartyManager.StateDowned ? new Color(1f, 0.6f, 0.2f) : new Color(0.5f, 0.5f, 0.5f);
                    UiKit.Rect(new Rect(p.x - 5, p.y - 5, 10, 10), col);
                    UiKit.ShadowLabel(new Rect(p.x + 8, p.y - UiKit.Px(10), UiKit.Px(140), UiKit.Px(20)), m.Name, lab, GameSession.ColorParty);
                }
            }

            var meS = ToScreen(_gc.LocalView.PosXZ);
            if (Visible(meS))
            {
                var me = L(meS);
                UiKit.Rect(new Rect(me.x - 6, me.y - 6, 12, 12), new Color(0, 0, 0, 0.8f));
                UiKit.Rect(new Rect(me.x - 5, me.y - 5, 10, 10), dead ? new Color(0.6f, 0.6f, 0.6f) : Color.white);     // v8: 내 위치 흰 사각형 (18.10)
            }
            GUI.EndClip();
        }

        /// <summary>
        /// v8 전체 맵 진영전 표시 (18.11, GUI.BeginClip(r) 안에서 호출):
        /// v11 거점 영토 색(블루·레드·중립 회색), 전선(소유가 다른 거점 영토 경계) 흰 선, 연결표 점선, 고립 남은 초, 깃발 + 게이지, 부활 거점(사망 중이면 클릭해서 선택)
        /// </summary>
        void DrawWarOverlay(float vw, float vh, float minX, float minZ, Rect r)
        {
            if (!WarSession.Known) return;
            var net = NetworkManager.Instance;
            double now = net != null ? net.EstServerNow : 0;
            Vector2 P(float wx, float wz) => new Vector2((wx - minX) / vw * r.width, r.height - (wz - minZ) / vh * r.height);
            float blink = 0.5f + 0.5f * Mathf.Sin(Time.time * 5f);

            // v11 거점 영토 색 (가장 가까운 거점, 2m 칸 텍스처): 내가 점령 가능한 거점 점멸, 고립은 어둡게, 전선은 흰 경계 (22.2)
            PaintTerritory();
            GUI.DrawTextureWithTexCoords(new Rect(0, 0, r.width, r.height), _mapTerr.Texture,
                new Rect(minX / (_mapTerr.W * _mapTerr.Cell), minZ / (_mapTerr.H * _mapTerr.Cell), vw / (_mapTerr.W * _mapTerr.Cell), vh / (_mapTerr.H * _mapTerr.Cell)), true);

            // 연결표 (점령은 이웃한 거점으로만): 거점 사이 점선
            float dot = Mathf.Max(2f, UiKit.Px(3));
            for (int a0 = 0; a0 < WarSession.Regions; a0++)
                foreach (int b0 in WarMapData.Adj[a0])
                {
                    if (b0 < a0) continue;
                    var pa = P(WarSession.Center(a0).x, WarSession.Center(a0).y);
                    var pb = P(WarSession.Center(b0).x, WarSession.Center(b0).y);
                    float len = Vector2.Distance(pa, pb);
                    int n = Mathf.Clamp(Mathf.FloorToInt(len / UiKit.Px(10)), 1, 400);
                    bool front = WarSession.Owner[a0] != WarSession.Owner[b0];
                    var dc = front ? new Color(1f, 0.95f, 0.6f, 0.85f) : new Color(1f, 1f, 1f, 0.35f);
                    for (int k = 1; k < n; k++)
                    {
                        var q = Vector2.Lerp(pa, pb, k / (float)n);
                        if (q.x < 0 || q.y < 0 || q.x > r.width || q.y > r.height) continue;
                        UiKit.Rect(new Rect(q.x - dot / 2, q.y - dot / 2, dot, dot), dc);
                    }
                }

            // 고립 거점 남은 초
            for (int reg = 0; reg < WarSession.Regions; reg++)
            {
                var st = WarSession.State[reg];
                if ((st.Flags & WarSession.FlagIsolated) == 0 || st.IsolateFlipMs <= 0) continue;
                int sec = Mathf.Max(0, Mathf.CeilToInt((float)((st.IsolateFlipMs - now) / 1000.0)));
                var c = P(WarSession.Center(reg).x, WarSession.Center(reg).y);
                UiKit.ShadowLabel(new Rect(c.x - 60, c.y + UiKit.Px(30), 120, UiKit.Px(20)), $"고립 {sec / 60}:{sec % 60:00}", UiKit.Sized(UiKit.LabelCenter, 13), new Color(1f, 0.5f, 0.45f));
            }
            // 깃발
            var flab = UiKit.Sized(UiKit.LabelCenter, 11);
            foreach (var f in WarSession.Flags)
            {
                var p = P(f.Pos.x, f.Pos.y);
                if (p.x < -20 || p.y < -20 || p.x > r.width + 20 || p.y > r.height + 20) continue;
                byte owner = WarSession.Owner[f.Region];
                var st = WarSession.State[f.Region];
                // v10 (20.11): 깃발 모양 (깃대 + 진영색 깃발), 점령 중이면 큰 게이지 고리 + 퍼센트
                float fh = UiKit.Px(24), fw = UiKit.Px(15), pole = Mathf.Max(2f, UiKit.Px(2.5f));
                UiKit.Rect(new Rect(p.x - pole / 2 - 1, p.y - fh - 1, pole + 2, fh + 2), new Color(0, 0, 0, 0.8f));
                UiKit.Rect(new Rect(p.x - pole / 2, p.y - fh, pole, fh), new Color(0.92f, 0.92f, 0.92f));
                var flagR = new Rect(p.x + pole / 2, p.y - fh, fw, fh * 0.55f);
                UiKit.Rect(new Rect(flagR.x - 1, flagR.y - 1, flagR.width + 2, flagR.height + 2), new Color(0, 0, 0, 0.8f));
                UiKit.Rect(flagR, GameSession.TeamColor(owner));
                if (st.Progress > 0)
                {
                    float pulse = st.Attackers > 0 ? 0.75f + 0.25f * blink : 0.6f;
                    Ring(new Vector2(p.x, p.y - fh * 0.5f), UiKit.Px(22), st.Progress / 100f, WarSession.GaugeColor(f.Region) * pulse, new Color(1, 1, 1, 0.25f), 36);
                    UiKit.ShadowLabel(new Rect(p.x - 40, p.y + UiKit.Px(4), 80, UiKit.Px(18)), $"<b>{st.Progress}%</b>", UiKit.Sized(UiKit.LabelCenter, 14));
                }
            }
            // 부활 거점 (내 진영 것만, 본진 거점 포함). 사망 중이면 쓸 수 있는 거점에 마우스를 올리면 강조 (19.16)
            bool dead = _gc.LocalDead;
            var slab = UiKit.Sized(UiKit.LabelCenter, 11);
            var mouseGui = Event.current.mousePosition;     // BeginClip 안 = 지도 좌표
            for (int i = 0; i < WarSession.SpawnPoints.Count; i++)
            {
                var sp = WarSession.SpawnPoints[i];
                if (WarSession.Owner[sp.Region] != GameSession.MyTeam) continue;
                var p = P(sp.Pos.x, sp.Pos.y);
                if (p.x < -20 || p.y < -20 || p.x > r.width + 20 || p.y > r.height + 20) continue;
                bool ok = WarSession.SpawnUsable(i, GameSession.MyTeam, now);
                bool selected = _gc.SelectedSpawn == i;
                bool isBase = WarSession.IsBase(sp.Region);
                float s = UiKit.Px(dead ? 24 : 18);      // v10 (20.11): 더 크게, 마우스를 올리면 강조
                var rect = new Rect(p.x - s / 2, p.y - s / 2, s, s);
                var hit = new Rect(rect.x - 6, rect.y - 6, rect.width + 12, rect.height + 12);
                bool hover = ok && hit.Contains(mouseGui);
                if (hover)
                {
                    float g = s * (1.9f + 0.15f * Mathf.Sin(Time.time * 8f));
                    UiKit.Rect(new Rect(p.x - g / 2, p.y - g / 2, g, g), new Color(1f, 0.95f, 0.4f, 0.55f));
                    UiKit.ShadowLabel(new Rect(p.x - 80, p.y - s - UiKit.Px(20), 160, UiKit.Px(18)), dead ? (isBase ? "본진에서 부활" : $"{WarSession.Label(sp.Region)}에서 부활") : (isBase ? "본진 부활 거점" : "부활 거점"), slab, new Color(1f, 0.95f, 0.6f));
                }
                if (selected) UiKit.Rect(new Rect(rect.x - 3, rect.y - 3, rect.width + 6, rect.height + 6), Color.white);
                UiKit.Rect(rect, ok ? (hover ? new Color(0.45f, 1f, 0.5f) : new Color(0.25f, 0.85f, 0.35f)) : new Color(0.45f, 0.45f, 0.45f));
                UiKit.ShadowLabel(rect, isBase ? "B" : "+", UiKit.Sized(UiKit.LabelCenter, dead ? 16 : 13));
                if (!ok && dead)
                {
                    var st = WarSession.State[sp.Region];
                    int sec = st.SpawnUnblockMs > now ? Mathf.CeilToInt((float)((st.SpawnUnblockMs - now) / 1000.0)) : 0;
                    if (sec > 0) UiKit.ShadowLabel(new Rect(p.x - 30, p.y + s / 2, 60, UiKit.Px(14)), $"{sec}초", slab, new Color(0.8f, 0.8f, 0.8f));
                }
                // 사망 중: 클릭해서 부활 거점 선택 (18.4)
                if (dead && ok && GUI.Button(hit, GUIContent.none, GUIStyle.none))
                    _gc.SelectSpawn(i);
            }
        }

        void OnDestroy()
        {
            if (_minimap != null) Destroy(_minimap);
            _mapTerr?.Destroy();
            s_lootVisible = false;
            Cursor.visible = true;
        }

        /// <summary>
        /// v9 사망 화면 (19.16): 처치자, 남은 초, 부활 위치, 관전 대상(←/→), 아래 [부활 위치 지정](전체 맵) · [타이틀로].
        /// 본진 버튼은 없다 (본진 거점도 지도에 있음). 고르지 않으면 본진 자동
        /// </summary>
        void DrawRespawnPanel()
        {
            var d = GameSession.Death;
            var net = NetworkManager.Instance;
            int sec = d != null && net != null ? Mathf.Max(0, Mathf.CeilToInt((float)((d.RespawnAtMs - net.EstServerNow) / 1000.0))) : 0;
            float w = Mathf.Min(UiKit.Px(600), Screen.width - 20), h = UiKit.Px(156);
            var r = new Rect((Screen.width - w) / 2, Screen.height - h - UiKit.Px(14), w, h);
            UiKit.Panel(r, 0.82f);
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(8), w, UiKit.Px(34)),
                $"<b>사망</b>  <color=#cccccc>처치자 {(d == null || string.IsNullOrEmpty(d.KillerName) ? "-" : d.KillerName)}</color>   부활까지 <b>{sec}초</b>",
                UiKit.Sized(UiKit.LabelCenter, 22), new Color(1f, 0.6f, 0.55f));
            string spawn;
            int sel = _gc.SelectedSpawn;
            if (sel != NetConst.SpawnPointBase && sel < WarSession.SpawnPoints.Count)
            {
                var sp = WarSession.SpawnPoints[sel];
                bool ok = net != null && WarSession.SpawnUsable(sel, GameSession.MyTeam, net.EstServerNow);
                string where = WarSession.IsBase(sp.Region) ? "본진" : $"{WarSession.Label(sp.Region)} 거점";
                spawn = $"부활 위치: {where}" + (ok ? "" : "  <color=#ff8a80>(지금 사용 불가 → 본진)</color>");
            }
            else spawn = "부활 위치: 본진 (자동)";
            GUI.Label(new Rect(r.x, r.y + UiKit.Px(46), w, UiKit.Px(24)), spawn, UiKit.Sized(UiKit.LabelCenter, 15));
            bool partySpec = _gc.Party != null && _gc.Party.HasAliveOther;
            string spec = _gc.SpectateTarget == 0 ? "사망 지점" : _gc.NameOf(_gc.SpectateTarget);
            GUI.Label(new Rect(r.x, r.y + UiKit.Px(72), w, UiKit.Px(24)),
                partySpec ? $"관전: {spec}   <color=#aaaaaa>(←/→ 파티원 전환)</color>" : $"관전: {spec}   <color=#aaaaaa>(교전 중인 플레이어 · ←/→ 다른 사람)</color>", UiKit.Sized(UiKit.LabelCenter, 15));
            float bh = UiKit.Px(40), by = r.yMax - bh - UiKit.Px(10);
            var btn = UiKit.Sized(UiKit.Button, 16);
            float bw = UiKit.Px(200), sw = UiKit.Px(52);
            // ← [부활 위치 지정] → · [타이틀로]
            float total = sw * 2 + bw + UiKit.Px(150) + UiKit.Px(30);
            float x0 = r.center.x - total / 2;
            if (GUI.Button(new Rect(x0, by, sw, bh), "◀", btn)) _gc.SpectateStep(-1);
            var main = new Rect(x0 + sw + UiKit.Px(10), by, bw, bh);
            UiKit.Rect(new Rect(main.x - 2, main.y - 2, main.width + 4, main.height + 4), new Color(0.3f, 0.85f, 0.4f, _gc.ShowMinimap ? 0.9f : 0.5f));
            if (GUI.Button(main, _gc.ShowMinimap ? "지도 닫기" : "부활 위치 지정", UiKit.Sized(UiKit.Button, 18))) _gc.ShowMinimap = !_gc.ShowMinimap;
            if (GUI.Button(new Rect(main.xMax + UiKit.Px(10), by, sw, bh), "▶", btn)) _gc.SpectateStep(1);
            if (GUI.Button(new Rect(main.xMax + sw + UiKit.Px(20), by, UiKit.Px(150), bh), "타이틀로", btn))
            {
                GameSession.Death = null;
                GameSession.TitleMessage = null;
                _gc.ReturnToTitle();
            }
        }
    }
}
