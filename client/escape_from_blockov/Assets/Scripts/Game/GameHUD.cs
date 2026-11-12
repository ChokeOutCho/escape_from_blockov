using Blockov.Net;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 전투 HUD (IMGUI, game-spec 12.2, 12.3):
    ///  좌상단 RTT(LatencyHUD) + 킬 피드 / 우상단 TOP 3 / 상단 가운데 접속 인원·에어드랍 공지 / 좌하단 HP·점수·킬
    ///  하단 가운데 슬롯 바(1 특수 무기 · 2 권총 · 3 붕대)·붕대 게이지 / 우하단 조작법(키보드·마우스 그림, 누르는 동안 반투명)
    ///  F 상호작용 문구·원형 게이지, 루팅 창 / 캐릭터 머리 위 이름·HP / 히트 마커 / 전체 맵(M) / 사망 결과창
    /// </summary>
    public sealed class GameHUD : MonoBehaviour
    {
        GameController _gc;

        // 마우스가 IMGUI 창 위에 있으면 사격하지 않는다 (LocalPlayerController가 조회)
        static Rect s_lootRect;
        static bool s_lootVisible;

        /// <summary>화면 좌표(아래가 0)가 클릭 가능한 HUD 창 위인가</summary>
        public static bool IsPointerOverUi(Vector2 screenPos)
        {
            if (!s_lootVisible) return false;
            return s_lootRect.Contains(new Vector2(screenPos.x, Screen.height - screenPos.y));
        }

        void Awake() => _gc = GetComponent<GameController>();

        void OnGUI()
        {
            if (_gc == null || _gc.LocalView == null) return;
            UiKit.Begin();
            var cam = _gc.Rig != null ? _gc.Rig.GetComponent<Camera>() : Camera.main;

            DrawCoverBars(cam);
            DrawNameplates(cam);
            DrawForecastLabels(cam);
            DrawAirdropArrows(cam);
            DrawKillFeed();
            DrawTop3();
            DrawStatus();
            DrawHitMarker();
            DrawWarBar();
            DrawAirdropNotice();
            DrawMapWarning();
            if (!_gc.LocalDead)
            {
                DrawSlotBar();
                DrawControls();
                DrawInteraction(cam);
                DrawFlagPrompt(cam);
                DrawLoot();
            }
            else s_lootVisible = false;
            if (_gc.ShowMinimap) DrawMinimap(cam);
            if (_gc.Party != null) _gc.Party.OnHudGUI();
            if (_gc.LocalDead) DrawRespawnPanel();
            DrawWarResult();
        }

        // 마우스 위치 (IMGUI 좌표가 아닌 화면 좌표, 아래가 0). 없으면 null
        static Vector2? MouseScreen()
        {
#if ENABLE_INPUT_SYSTEM
            var m = UnityEngine.InputSystem.Mouse.current;
            if (m != null) return m.position.ReadValue();
#endif
            return null;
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
                if (v == null || v.IsDying) return;
                Vector3 sp = cam.WorldToScreenPoint(v.transform.position + Vector3.up * 2.4f);
                if (sp.z < 0 || sp.x < -100 || sp.x > Screen.width + 100 || sp.y < -100 || sp.y > Screen.height + 100) return;
                float x = sp.x, y = Screen.height - sp.y;
                // 이름표 색 (18.10): 나 흰색 / 파티원 연두 / 진영색
                var nameColor = local ? Color.white : v.IsPartyMember ? GameSession.ColorParty : Color.Lerp(GameSession.TeamColor(v.Team), Color.white, 0.35f);
                UiKit.ShadowLabel(new Rect(x - 100, y - UiKit.Px(30), 200, UiKit.Px(22)), v.DisplayName, style, nameColor);
                // 다른 플레이어 체력 바는 마우스로 그 캐릭터를 가리킬 때만 (캐릭터 중심과 화면 거리 40px 이내, 12.3)
                if (!local)
                {
                    if (mouse == null) return;
                    Vector3 body = cam.WorldToScreenPoint(v.transform.position + Vector3.up * 1.0f);
                    if ((new Vector2(body.x, body.y) - mouse.Value).sqrMagnitude > hover * hover) return;
                }
                float t = v.MaxHp > 0 ? (float)v.Hp / v.MaxHp : 0;
                UiKit.Bar(new Rect(x - barW / 2, y - UiKit.Px(6), barW, barH), t,
                    local ? new Color(0.3f, 0.75f, 1f) : new Color(0.95f, 0.3f, 0.25f), new Color(0, 0, 0, 0.6f));
            }

            foreach (var r in _gc.RemoteCharacters) Plate(r, false);
            Plate(_gc.LocalView, true);
        }

        void DrawKillFeed()
        {
            float y = UiKit.Px(40);
            var style = UiKit.Sized(UiKit.Label, 16);
            foreach (var f in _gc.Feed)
            {
                UiKit.ShadowLabel(new Rect(UiKit.Px(12), y, UiKit.Px(500), UiKit.Px(24)), f.Text, style, new Color(1f, 0.85f, 0.6f));
                y += UiKit.Px(24);
            }
        }

        void DrawTop3()
        {
            float w = UiKit.Px(260), row = UiKit.Px(30);
            var top = GameSession.Top3;
            float h = UiKit.Px(40) + row * Mathf.Max(1, top.Count) + UiKit.Px(8);
            var r = new Rect(Screen.width - w - UiKit.Px(12), UiKit.Px(12), w, h);
            UiKit.Panel(r);
            var head = UiKit.Sized(UiKit.Label, 18);
            GUI.Label(new Rect(r.x + UiKit.Px(12), r.y + UiKit.Px(6), w, UiKit.Px(28)), "<b>TOP 3</b>", head);
            var style = UiKit.Sized(UiKit.Label, 18);
            var right = UiKit.Sized(UiKit.LabelRight, 18);
            float y = r.y + UiKit.Px(40);
            if (top.Count == 0)
                GUI.Label(new Rect(r.x + UiKit.Px(12), y, w, row), "<color=#999999>-</color>", style);
            Color[] medal = { new Color(1f, 0.84f, 0.2f), new Color(0.8f, 0.85f, 0.9f), new Color(0.85f, 0.55f, 0.3f) };
            foreach (var e in top)
            {
                bool me = e.PlayerId == GameSession.MyPlayerId;
                var c = e.Rank >= 1 && e.Rank <= 3 ? medal[e.Rank - 1] : Color.white;
                string name = $"<color=#{ColorUtility.ToHtmlStringRGB(me ? Color.white : Color.Lerp(GameSession.TeamColor(e.Team), Color.white, 0.3f))}>{e.Name}</color>";
                GUI.Label(new Rect(r.x + UiKit.Px(12), y, UiKit.Px(30), row), $"<color=#{ColorUtility.ToHtmlStringRGB(c)}>{e.Rank}</color>", style);
                GUI.Label(new Rect(r.x + UiKit.Px(44), y, w - UiKit.Px(130), row), name, style);
                GUI.Label(new Rect(r.x, y, w - UiKit.Px(12), row), e.Score.ToString(), right);
                y += row;
            }
        }

        void DrawStatus()
        {
            float w = UiKit.Px(340), h = UiKit.Px(110);
            var r = new Rect(UiKit.Px(12), Screen.height - h - UiKit.Px(12), w, h);
            UiKit.Panel(r);
            var style = UiKit.Sized(UiKit.Label, 18);
            GUI.Label(new Rect(r.x + UiKit.Px(12), r.y + UiKit.Px(8), w, UiKit.Px(26)),
                $"<b>{GameSession.MyName}</b>  <color=#{ColorUtility.ToHtmlStringRGB(GameSession.TeamColor(GameSession.MyTeam))}>{GameSession.TeamName(GameSession.MyTeam)} 진영</color>  <color=#999999>#{GameSession.MyPlayerId}</color>", style);
            var v = _gc.LocalView;
            float t = v.MaxHp > 0 ? (float)GameSession.Hp / v.MaxHp : 0;
            var bar = new Rect(r.x + UiKit.Px(12), r.y + UiKit.Px(40), w - UiKit.Px(24), UiKit.Px(20));
            UiKit.Bar(bar, t, Color.Lerp(new Color(0.9f, 0.25f, 0.2f), new Color(0.3f, 0.85f, 0.4f), t), new Color(0.15f, 0.15f, 0.15f, 0.9f));
            GUI.Label(bar, $"HP {GameSession.Hp} / {v.MaxHp}", UiKit.Sized(UiKit.LabelCenter, 15));
            GUI.Label(new Rect(r.x + UiKit.Px(12), r.y + UiKit.Px(70), w, UiKit.Px(28)),
                $"점수 <b>{GameSession.Score}</b>    킬 <b>{GameSession.Kills}</b>", style);

            // 디버그: 좌표·섹터·시계
            var p = v.PosXZ;
            var dbg = UiKit.Sized(UiKit.LabelRight, 13);
            dbg.normal.textColor = new Color(1, 1, 1, 0.55f);
            var net = NetworkManager.Instance;
            string clock = net != null ? $"offset {net.Clock.OffsetMs:0}ms" : "";
            GUI.Label(new Rect(0, Screen.height - UiKit.Px(24), Screen.width - UiKit.Px(10), UiKit.Px(20)),
                $"({p.x:0.0}, {p.y:0.0})  {GameSession.RegionLabelAt(p)}  {clock}  zoom {(_gc.Rig ? _gc.Rig.Zoom : 0):0}", dbg);
        }

        void DrawHitMarker()
        {
            float age = Time.time - _gc.LastHitMarkerTime;
            if (age > 0.15f) return;
#if ENABLE_INPUT_SYSTEM
            var mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse == null) return;
            var mp = mouse.position.ReadValue();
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
            var r = new Rect((Screen.width - w) * 0.5f, UiKit.Px(12), w, h);
            UiKit.Panel(r);
            int l = WarSession.CountOwned(GameSession.TeamL), rr = WarSession.Regions - l;
            var bar = new Rect(r.x + UiKit.Px(70), r.y + UiKit.Px(8), w - UiKit.Px(140), h - UiKit.Px(16));
            float split = bar.width * l / WarSession.Regions;
            UiKit.Rect(new Rect(bar.x, bar.y, split, bar.height), GameSession.ColorL);
            UiKit.Rect(new Rect(bar.x + split, bar.y, bar.width - split, bar.height), GameSession.ColorR);
            UiKit.Rect(new Rect(bar.x + bar.width * 0.5f - 1, bar.y - 2, 2, bar.height + 4), new Color(1, 1, 1, 0.7f));
            var lab = UiKit.Sized(UiKit.LabelCenter, 16);
            UiKit.ShadowLabel(bar, $"<b>L {l} : {rr} R</b>", lab);
            var side = UiKit.Sized(UiKit.LabelCenter, 14);
            UiKit.ShadowLabel(new Rect(r.x, r.y, UiKit.Px(70), h), $"L {WarSession.TeamCountL}", side, GameSession.ColorL);
            UiKit.ShadowLabel(new Rect(r.xMax - UiKit.Px(70), r.y, UiKit.Px(70), h), $"R {WarSession.TeamCountR}", side, GameSession.ColorR);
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

        /// <summary>v8 깃발 F 안내·참여 표시 (18.3, 18.11)</summary>
        void DrawFlagPrompt(Camera cam)
        {
            var cm = _gc.Containers;
            if (cm == null || cam == null || cm.FlagTarget < 0 || !WarSession.TryFlag(cm.FlagTarget, out var f)) return;
            Vector3 sp = cam.WorldToScreenPoint(new Vector3(f.Pos.x, 4.3f, f.Pos.y));
            if (sp.z < 0) return;
            var c = new Vector2(sp.x, Screen.height - sp.y);
            var s = WarSession.State[f.Region];
            bool own = WarSession.Owner[f.Region] == GameSession.MyTeam;
            float rad = UiKit.Px(26);
            var attacker = GameSession.TeamColor(WarSession.Owner[f.Region] == GameSession.TeamL ? GameSession.TeamR : GameSession.TeamL);
            UiKit.Rect(new Rect(c.x - rad * 0.7f, c.y - rad * 0.7f, rad * 1.4f, rad * 1.4f), new Color(0, 0, 0, 0.35f));
            Ring(c, rad, s.Progress / 100f, attacker, new Color(1, 1, 1, 0.25f));
            UiKit.ShadowLabel(new Rect(c.x - rad, c.y - rad, rad * 2, rad * 2), $"{s.Progress}%", UiKit.Sized(UiKit.LabelCenter, 13));
            string verb = own ? "방어" : "점령";
            string text = cm.Capturing ? $"{verb} 중  <color=#9fd0ff>▲{s.Attackers}</color> <color=#ffb0a0>▼{s.Defenders}</color>"
                                       : $"<b>F</b>를 눌러 {verb}  <color=#bbbbbb>({WarSession.Label(f.Region)})</color>";
            var r = new Rect(c.x - UiKit.Px(160), c.y + rad + UiKit.Px(6), UiKit.Px(320), UiKit.Px(30));
            UiKit.Panel(new Rect(r.x + UiKit.Px(30), r.y, r.width - UiKit.Px(60), r.height), 0.5f);
            UiKit.ShadowLabel(r, text, UiKit.Sized(UiKit.LabelCenter, 17));
        }

        /// <summary>v8 전쟁 결과 (18.5): 승리 진영·MVP·초기화까지 남은 초</summary>
        void DrawWarResult()
        {
            if (WarSession.WarStateValue != 1 || WarSession.LastResult == null) return;
            var res = WarSession.LastResult.Value;
            var net = NetworkManager.Instance;
            int sec = net != null ? Mathf.Max(0, Mathf.CeilToInt((float)((WarSession.StateEndMs - net.EstServerNow) / 1000.0))) : 0;
            float w = UiKit.Px(560), h = UiKit.Px(230);
            var r = new Rect((Screen.width - w) / 2, Screen.height * 0.22f, w, h);
            UiKit.Panel(r, 0.85f);
            var wc = GameSession.TeamColor(res.Winner);
            Border(r, UiKit.Px(3), wc);
            bool win = res.Winner == GameSession.MyTeam;
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(16), w, UiKit.Px(50)), $"<b>{GameSession.TeamName(res.Winner)} 진영 승리</b>", UiKit.Sized(UiKit.LabelCenter, 36), wc);
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(70), w, UiKit.Px(28)), win ? "승리했습니다!" : "패배했습니다", UiKit.Sized(UiKit.LabelCenter, 20));
            var st = UiKit.Sized(UiKit.LabelCenter, 17);
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(110), w, UiKit.Px(26)),
                $"MVP  <color=#{ColorUtility.ToHtmlStringRGB(GameSession.ColorL)}>{res.MvpLName} ({res.MvpLScore})</color>   ·   <color=#{ColorUtility.ToHtmlStringRGB(GameSession.ColorR)}>{res.MvpRName} ({res.MvpRScore})</color>", st);
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(146), w, UiKit.Px(26)), $"전쟁 시간 {res.DurationSec / 60}분 {res.DurationSec % 60}초", st, new Color(1, 1, 1, 0.75f));
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(182), w, UiKit.Px(26)), $"{sec}초 뒤 영토를 초기화하고 전원 본진에서 다시 시작합니다", st, new Color(1f, 0.9f, 0.6f));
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
            if (ObstacleMap.Hash == GameSession.MapHash) return;
            var style = UiKit.Sized(UiKit.LabelCenter, 16);
            UiKit.ShadowLabel(new Rect(0, UiKit.Px(106), Screen.width, UiKit.Px(24)),
                $"맵 데이터가 서버와 다릅니다 (서버 0x{GameSession.MapHash:X8} / 클라 0x{ObstacleMap.Hash:X8}) — Blockov/Map 도구로 BMP를 다시 가져오세요",
                style, new Color(1f, 0.45f, 0.4f));
        }

        ////////////////////////////////////////////////////////////////
        // 슬롯 바 · 붕대 게이지 (19.1, 19.4)
        ////////////////////////////////////////////////////////////////
        void DrawSlotBar()
        {
            float sw = UiKit.Px(150), sh = UiKit.Px(64), gap = UiKit.Px(8);
            float total = sw * 3 + gap * 2;
            float x0 = (Screen.width - total) * 0.5f, y = Screen.height - sh - UiKit.Px(16);
            var small = UiKit.Sized(UiKit.Label, 13);
            var name = UiKit.Sized(UiKit.LabelCenter, 18);
            var sub = UiKit.Sized(UiKit.LabelCenter, 13);

            byte sid = GameSession.SpecialWeaponId;
            GameSession.Weapons.TryGetValue(sid, out var sw1);
            string specialSub = sid == 0 ? "비어 있음" : (sw1 != null && sw1.Durability > 0 ? $"내구도 {GameSession.SpecialDurability} / {sw1.Durability}" : "");
            float bandage = _gc.Local != null ? _gc.Local.BandageProgress : -1f;

            for (int i = 0; i < 3; i++)
            {
                byte slot = (byte)(i + 1);
                var r = new Rect(x0 + i * (sw + gap), y, sw, sh);
                bool selected = slot == GameSession.Equipped || (slot == 3 && bandage >= 0);
                bool empty = (slot == 1 && sid == 0) || (slot == 3 && GameSession.Bandages == 0);
                UiKit.Panel(r, selected ? 0.72f : 0.5f);
                if (slot == 3 && bandage >= 0)
                    UiKit.Rect(new Rect(r.x, r.y, r.width * bandage, r.height), new Color(0.3f, 0.8f, 0.4f, 0.35f));
                if (selected) Border(r, UiKit.Px(2), new Color(1f, 0.85f, 0.25f));
                GUI.Label(new Rect(r.x + UiKit.Px(6), r.y + UiKit.Px(2), UiKit.Px(20), UiKit.Px(18)), $"<color=#bbbbbb>{slot}</color>", small);
                string title, detail;
                if (slot == 1) { title = sid == 0 ? "특수 무기" : GameSession.WeaponName(sid); detail = specialSub; }
                else if (slot == 2) { title = GameSession.WeaponName(GameSession.PistolWeaponId); detail = "무한"; }
                else { title = $"붕대  x{GameSession.Bandages}"; detail = bandage >= 0 ? $"사용 중 {(1f - bandage) * GameSession.BandageSeconds:0.0}s" : $"+{GameSession.BandageHeal} HP · 2초"; }
                var col = empty ? new Color(0.6f, 0.6f, 0.6f) : Color.white;
                UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(8), r.width, UiKit.Px(26)), title, name, col);
                UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(36), r.width, UiKit.Px(20)), detail, sub, new Color(0.85f, 0.85f, 0.85f));
            }

            // 붕대 사용 게이지 (슬롯 바 위)
            if (bandage >= 0)
            {
                float bw = UiKit.Px(260), bh = UiKit.Px(14);
                var br = new Rect((Screen.width - bw) * 0.5f, y - UiKit.Px(30), bw, bh);
                UiKit.Bar(br, bandage, new Color(0.35f, 0.85f, 0.45f), new Color(0, 0, 0, 0.6f));
                UiKit.ShadowLabel(new Rect(br.x, br.y - UiKit.Px(20), bw, UiKit.Px(18)), "붕대 사용 중 · 이동 속도 절반 (사격·구르기·전환 시 취소)", UiKit.Sized(UiKit.LabelCenter, 13));
            }
        }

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
            bool W = false, A = false, S = false, D = false, shift = false, space = false, k1 = false, k2 = false, k3 = false, f = false, m = false;
            bool lmb = false, moved = false, wheel = false;
#if ENABLE_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null)
            {
                W = kb.wKey.isPressed; A = kb.aKey.isPressed; S = kb.sKey.isPressed; D = kb.dKey.isPressed;
                shift = kb.shiftKey.isPressed; space = kb.spaceKey.isPressed;
                k1 = kb.digit1Key.isPressed; k2 = kb.digit2Key.isPressed; k3 = kb.digit3Key.isPressed;
                f = kb.fKey.isPressed; m = kb.mKey.isPressed;
            }
            var mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse != null)
            {
                lmb = mouse.leftButton.isPressed;
                moved = mouse.delta.ReadValue().sqrMagnitude > 0.5f;
                wheel = Mathf.Abs(mouse.scroll.ReadValue().y) > 0.01f;
            }
#endif
            float k = UiKit.Px(34), g = UiKit.Px(4);
            float pw = UiKit.Px(480), ph = UiKit.Px(150);
            var p = new Rect(Screen.width - pw - UiKit.Px(12), Screen.height - ph - UiKit.Px(32), pw, ph);
            UiKit.Panel(p, 0.35f);
            var cap = UiKit.Sized(UiKit.LabelCenter, 11);
            float x = p.x + UiKit.Px(10), y = p.y + UiKit.Px(8);

            // 이동 WASD
            Key(new Rect(x + k + g, y, k, k), "W", W);
            Key(new Rect(x, y + k + g, k, k), "A", A);
            Key(new Rect(x + k + g, y + k + g, k, k), "S", S);
            Key(new Rect(x + (k + g) * 2, y + k + g, k, k), "D", D);
            Caption(new Rect(x, y + k * 2 + g * 2, k * 3 + g * 2, UiKit.Px(14)), "이동", cap);

            // Shift / Space
            float row3 = y + k * 2 + g * 2 + UiKit.Px(18);
            Key(new Rect(x, row3, UiKit.Px(64), k), "Shift", shift);
            Caption(new Rect(x, row3 + k + 1, UiKit.Px(64), UiKit.Px(14)), "달리기", cap);
            var spaceR = new Rect(x + UiKit.Px(64) + g, row3, UiKit.Px(120), k);
            float cd = _gc.Local != null ? _gc.Local.RollCooldown01 : 0;
            Key(spaceR, cd > 0 ? $"{cd * GameSession.RollCooldown:0.0}s" : "Space", space);
            if (cd > 0)
            {
                UiKit.Rect(new Rect(spaceR.x, spaceR.y, spaceR.width * cd, spaceR.height), new Color(0, 0, 0, 0.45f));
                Ring(new Vector2(spaceR.xMax - UiKit.Px(14), spaceR.center.y), UiKit.Px(10), 1f - cd, new Color(1f, 0.85f, 0.3f), new Color(1, 1, 1, 0.2f), 20);
            }
            Caption(new Rect(spaceR.x, row3 + k + 1, spaceR.width, UiKit.Px(14)), "구르기 (쿨 3초)", cap);

            // 1 2 3 / F / M
            float x2 = x + (k + g) * 3 + UiKit.Px(14);
            Key(new Rect(x2, y, k, k), "1", k1);
            Key(new Rect(x2 + k + g, y, k, k), "2", k2);
            Key(new Rect(x2 + (k + g) * 2, y, k, k), "3", k3);
            Caption(new Rect(x2, y + k + 1, k * 3 + g * 2, UiKit.Px(14)), "특수무기·권총·붕대", cap);
            float y2 = y + k + g + UiKit.Px(14);
            Key(new Rect(x2, y2, k, k), "F", f);
            Caption(new Rect(x2 - UiKit.Px(10), y2 + k + 1, k + UiKit.Px(20), UiKit.Px(14)), "열기·점령", cap);
            Key(new Rect(x2 + (k + g), y2, k, k), "M", m);
            Caption(new Rect(x2 + (k + g) - UiKit.Px(6), y2 + k + 1, k + UiKit.Px(12), UiKit.Px(14)), "지도", cap);
            bool pk = false;
#if ENABLE_INPUT_SYSTEM
            pk = kb != null && kb.pKey.isPressed;
#endif
            Key(new Rect(x2 + (k + g) * 2, y2, k, k), "P", pk);
            Caption(new Rect(x2 + (k + g) * 2 - UiKit.Px(6), y2 + k + 1, k + UiKit.Px(12), UiKit.Px(14)), "파티", cap);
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
            GUI.Label(new Rect(lx, my + UiKit.Px(20), UiKit.Px(90), UiKit.Px(18)), "<color=#66ccff>휠</color> 지도 줌", lab);
            GUI.Label(new Rect(lx, my + UiKit.Px(40), UiKit.Px(90), UiKit.Px(18)), "움직여 조준", lab);
            GUI.Label(new Rect(lx, my + UiKit.Px(60), UiKit.Px(90), UiKit.Px(18)), "<color=#b9f28c>우클릭</color> 아군 초대", lab);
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
            float w = UiKit.Px(380), h = UiKit.Px(200);
            var r = new Rect(Screen.width * 0.5f + UiKit.Px(80), Screen.height * 0.5f - h * 0.5f, w, h);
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

            var hint = UiKit.Sized(UiKit.LabelCenter, 12);
            Caption(new Rect(r.x, r.yMax - UiKit.Px(24), w, UiKit.Px(18)), "특수 무기은 덮어씁니다 · 붕대는 최대 5개 · F/Esc 닫기 · 3m 벗어나면 닫힘", hint);
        }

        ////////////////////////////////////////////////////////////////
        // 전체 맵 (M): 구역 번호 1~100(3x3 섹터), 나, 카메라 범위, 에어드랍. 적은 표시하지 않음 (19.8, 20.3, 21.2~21.3)
        //  휠 = 1~8배 줌(마우스 지점 고정), 좌클릭 드래그 = 이동. 열 때마다 1배·내 위치 기준
        ////////////////////////////////////////////////////////////////
        const float MapMaxZoom = 8f;
        Texture2D _minimap;
        GUIStyle _regionStyle;
        int _regionStyleSize = -1;
        float _mapZoom = 1f;
        Vector2 _mapCenter;
        Rect _mapRect;
        bool _mapWasOpen, _mapDragging;

        float MapViewSize => ObstacleMap.Size / _mapZoom;

        void ClampMapCenter()
        {
            float half = MapViewSize * 0.5f;
            _mapCenter.x = Mathf.Clamp(_mapCenter.x, half, ObstacleMap.Size - half);
            _mapCenter.y = Mathf.Clamp(_mapCenter.y, half, ObstacleMap.Size - half);
        }

        // Input System 화면 좌표(아래가 0) → 월드 (x, z)
        Vector2 MapScreenToWorld(Vector2 screen)
        {
            var gui = new Vector2(screen.x, Screen.height - screen.y);
            float v = MapViewSize;
            float minX = _mapCenter.x - v * 0.5f, minZ = _mapCenter.y - v * 0.5f;
            return new Vector2(minX + (gui.x - _mapRect.x) / _mapRect.width * v, minZ + (_mapRect.yMax - gui.y) / _mapRect.height * v);
        }

        void Update()
        {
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
            var mp = mouse.position.ReadValue();
            var gui = new Vector2(mp.x, Screen.height - mp.y);
            bool inside = _mapRect.Contains(gui);

            float scroll = mouse.scroll.ReadValue().y;
            if (inside && Mathf.Abs(scroll) > 0.01f)
            {
                Vector2 before = MapScreenToWorld(mp);
                _mapZoom = Mathf.Clamp(_mapZoom * (scroll > 0 ? 1.25f : 0.8f), 1f, MapMaxZoom);
                // 마우스가 가리키던 지점이 그대로 마우스 아래에 오도록
                float v = MapViewSize;
                float fx = (gui.x - _mapRect.x) / _mapRect.width, fz = (_mapRect.yMax - gui.y) / _mapRect.height;
                _mapCenter = new Vector2(before.x - (fx - 0.5f) * v, before.y - (fz - 0.5f) * v);
                ClampMapCenter();
            }

            if (mouse.leftButton.wasPressedThisFrame && inside) _mapDragging = true;
            if (!mouse.leftButton.isPressed) _mapDragging = false;
            if (_mapDragging)
            {
                var d = mouse.delta.ReadValue();
                float k = MapViewSize / _mapRect.width;
                _mapCenter -= new Vector2(d.x * k, d.y * k);
                ClampMapCenter();
            }
#endif
        }

        void DrawMinimap(Camera cam)
        {
            if (_minimap == null) _minimap = ObstacleMap.BuildMinimap(Mathf.RoundToInt(ObstacleMap.Size));   // 1px = 1m
            if (!_mapWasOpen) { _mapZoom = 1f; _mapCenter = _gc.LocalView.PosXZ; ClampMapCenter(); }
            float band = UiKit.Px(22);
            float size = Mathf.Min(Screen.width, Screen.height) * 0.8f;
            var r = new Rect((Screen.width - size) / 2, (Screen.height - size) / 2 + UiKit.Px(16), size, size);
            _mapRect = r;
            UiKit.Rect(new Rect(r.x - band - 6, r.y - band - UiKit.Px(36), r.width + band * 2 + 12, r.height + band * 2 + UiKit.Px(42)), new Color(0, 0, 0, 0.8f));
            GUI.Label(new Rect(r.x - band, r.y - band - UiKit.Px(34), r.width + band * 2, UiKit.Px(28)),
                $"<b>전체 맵</b>  <color=#aaaaaa>(M/Esc 닫기 · 휠 줌 x{_mapZoom:0.0} · 드래그 · 구역 {SectorGrid.DefaultSectorSize * GameSession.RegionSectors}m · 깃발 점령 가능 구역 점멸 · 초록 부활 거점 · 연두 파티원 · 주황 에어드랍)</color>", UiKit.Sized(UiKit.Label, 16));

            float v = MapViewSize;
            float minX = _mapCenter.x - v * 0.5f, minZ = _mapCenter.y - v * 0.5f;
            float S = ObstacleMap.Size;
            GUI.DrawTextureWithTexCoords(r, _minimap, new Rect(minX / S, minZ / S, v / S, v / S), false);

            Vector2 ToScreen(Vector2 w) => new Vector2(r.x + (w.x - minX) / v * r.width, r.yMax - (w.y - minZ) / v * r.height);
            bool Visible(Vector2 p) => p.x >= r.x - 2 && p.x <= r.xMax + 2 && p.y >= r.y - 2 && p.y <= r.yMax + 2;

            GUI.BeginClip(r);
            Vector2 L(Vector2 p) => new Vector2(p.x - r.x, p.y - r.y);
            DrawWarOverlay(v, minX, minZ, r);

            // 구역(3x3 섹터 = 150m) 경계선 굵게 + 가운데 큰 번호 1~100 (21.2)
            float reg = SectorGrid.DefaultSectorSize * GameSession.RegionSectors;
            int regCount = GameSession.RegionCount;
            float regPx = reg / v * r.width;
            var border = new Color(0.95f, 0.9f, 0.7f, 0.45f);
            float bw = Mathf.Max(2f, UiKit.Px(2));
            for (int i = 0; i <= regCount; i++)
            {
                var px = L(ToScreen(new Vector2(i * reg, i * reg)));
                if (px.x >= -bw && px.x <= r.width + bw) UiKit.Rect(new Rect(px.x - bw / 2, 0, bw, r.height), border);
                if (px.y >= -bw && px.y <= r.height + bw) UiKit.Rect(new Rect(0, px.y - bw / 2, r.width, bw), border);
            }
            int rfs = Mathf.Clamp(Mathf.RoundToInt(regPx * 0.32f), 10, 72);
            if (_regionStyle == null || _regionStyleSize != rfs)
            {
                _regionStyle = new GUIStyle(UiKit.LabelCenter) { fontSize = rfs, fontStyle = FontStyle.Bold, richText = false, clipping = TextClipping.Overflow };
                _regionStyle.normal.textColor = new Color(1f, 1f, 1f, 0.3f);
                _regionStyleSize = rfs;
            }
            if (Event.current.type == EventType.Repaint)
                for (int gy = 0; gy < regCount; gy++)
                    for (int gx = 0; gx < regCount; gx++)
                    {
                        var c = L(ToScreen(new Vector2((gx + 0.5f) * reg, (gy + 0.5f) * reg)));
                        if (c.x < -regPx || c.x > r.width + regPx || c.y < -regPx || c.y > r.height + regPx) continue;
                        GUI.Label(new Rect(c.x - regPx / 2, c.y - regPx / 2, regPx, regPx),
                            GameSession.RegionNumber(gx * GameSession.RegionSectors, gy * GameSession.RegionSectors).ToString(), _regionStyle);
                    }

            // 카메라가 보는 범위
            if (cam != null && cam.orthographic)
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

            // 파티원 (3x3 밖이어도 SC_PARTY_POS로, 18.9)
            if (_gc.Party != null)
            {
                var lab = UiKit.Sized(UiKit.Label, 13);
                foreach (var m in _gc.Party.Members)
                {
                    if (m.Id == GameSession.MyPlayerId || !m.HasPos) continue;
                    var sp = ToScreen(m.Pos);
                    if (!Visible(sp)) continue;
                    var p = L(sp);
                    UiKit.Rect(new Rect(p.x - 5, p.y - 5, 10, 10), m.Alive ? GameSession.ColorParty : new Color(0.5f, 0.5f, 0.5f));
                    UiKit.ShadowLabel(new Rect(p.x + 8, p.y - UiKit.Px(10), UiKit.Px(140), UiKit.Px(20)), m.Name, lab, GameSession.ColorParty);
                }
            }

            var meS = ToScreen(_gc.LocalView.PosXZ);
            if (Visible(meS))
            {
                var me = L(meS);
                UiKit.Rect(new Rect(me.x - 6, me.y - 6, 12, 12), new Color(0, 0, 0, 0.8f));
                UiKit.Rect(new Rect(me.x - 5, me.y - 5, 10, 10), Color.white);     // v8: 내 위치 흰 사각형 (18.10)
            }
            GUI.EndClip();
        }

        /// <summary>
        /// v8 전체 맵 진영전 표시 (18.11, GUI.BeginClip(r) 안에서 호출):
        /// 구역 진영색, 전선(소유가 다른 구역 사이 변) 굵은 선, 고립 구역 남은 초, 깃발 + 게이지, 부활 거점(사망 중이면 클릭해서 선택)
        /// </summary>
        void DrawWarOverlay(float v, float minX, float minZ, Rect r)
        {
            if (!WarSession.Known) return;
            var net = NetworkManager.Instance;
            double now = net != null ? net.EstServerNow : 0;
            float S = WarSession.RegionSize;
            Vector2 P(float wx, float wz) => new Vector2((wx - minX) / v * r.width, r.height - (wz - minZ) / v * r.height);
            float blink = 0.5f + 0.5f * Mathf.Sin(Time.time * 5f);

            // 구역 색
            for (int reg = 0; reg < WarSession.Regions; reg++)
            {
                var a = P(WarSession.RegionX(reg) * S, (WarSession.RegionY(reg) + 1) * S);
                var b = P((WarSession.RegionX(reg) + 1) * S, WarSession.RegionY(reg) * S);
                var c = GameSession.TeamColor(WarSession.Owner[reg]);
                c.a = WarSession.IsBase(reg) ? 0.32f : 0.2f;
                if (WarSession.CapturableBy(GameSession.MyTeam, reg)) c.a += 0.12f * blink;     // 내가 점령 가능한 구역 점멸
                UiKit.Rect(new Rect(a.x, a.y, b.x - a.x, b.y - a.y), c);
                var st = WarSession.State[reg];
                if ((st.Flags & WarSession.FlagIsolated) != 0 && st.IsolateFlipMs > 0)
                {
                    int sec = Mathf.Max(0, Mathf.CeilToInt((float)((st.IsolateFlipMs - now) / 1000.0)));
                    UiKit.Rect(new Rect(a.x, a.y, b.x - a.x, b.y - a.y), new Color(0, 0, 0, 0.25f));
                    UiKit.ShadowLabel(new Rect(a.x, b.y - UiKit.Px(22), b.x - a.x, UiKit.Px(20)), $"고립 {sec / 60}:{sec % 60:00}", UiKit.Sized(UiKit.LabelCenter, 13), new Color(1f, 0.5f, 0.45f));
                }
            }
            // 전선
            float lw = Mathf.Max(3f, UiKit.Px(4));
            var front = new Color(1f, 1f, 1f, 0.9f);
            for (int reg = 0; reg < WarSession.Regions; reg++)
            {
                int cx = WarSession.RegionX(reg), cy = WarSession.RegionY(reg);
                if (cx + 1 < WarSession.RC && WarSession.Owner[reg] != WarSession.Owner[reg + 1])
                {
                    var a = P((cx + 1) * S, (cy + 1) * S); var b = P((cx + 1) * S, cy * S);
                    UiKit.Rect(new Rect(a.x - lw / 2, a.y, lw, b.y - a.y), front);
                }
                if (cy + 1 < WarSession.RC && WarSession.Owner[reg] != WarSession.Owner[reg + WarSession.RC])
                {
                    var a = P(cx * S, (cy + 1) * S); var b = P((cx + 1) * S, (cy + 1) * S);
                    UiKit.Rect(new Rect(a.x, a.y - lw / 2, b.x - a.x, lw), front);
                }
            }
            // 깃발
            var flab = UiKit.Sized(UiKit.LabelCenter, 11);
            foreach (var f in WarSession.Flags)
            {
                var p = P(f.Pos.x, f.Pos.y);
                if (p.x < -20 || p.y < -20 || p.x > r.width + 20 || p.y > r.height + 20) continue;
                byte owner = WarSession.Owner[f.Region];
                var st = WarSession.State[f.Region];
                float s = UiKit.Px(10);
                UiKit.Rect(new Rect(p.x - s / 2 - 1, p.y - s / 2 - 1, s + 2, s + 2), new Color(0, 0, 0, 0.8f));
                UiKit.Rect(new Rect(p.x - s / 2, p.y - s / 2, s, s), GameSession.TeamColor(owner));
                if (st.Progress > 0)
                {
                    var atk = GameSession.TeamColor(owner == GameSession.TeamL ? GameSession.TeamR : GameSession.TeamL);
                    Ring(p, UiKit.Px(11), st.Progress / 100f, atk, new Color(1, 1, 1, 0.2f), 24);
                    UiKit.ShadowLabel(new Rect(p.x - 30, p.y + UiKit.Px(10), 60, UiKit.Px(14)), $"{st.Progress}%", flab);
                }
            }
            // 부활 거점 (내 진영 것만)
            bool dead = _gc.LocalDead;
            var slab = UiKit.Sized(UiKit.LabelCenter, 11);
            for (int i = 0; i < WarSession.SpawnPoints.Count; i++)
            {
                var sp = WarSession.SpawnPoints[i];
                if (WarSession.Owner[sp.Region] != GameSession.MyTeam) continue;
                var p = P(sp.Pos.x, sp.Pos.y);
                if (p.x < -20 || p.y < -20 || p.x > r.width + 20 || p.y > r.height + 20) continue;
                bool ok = WarSession.SpawnUsable(i, GameSession.MyTeam, now);
                bool selected = _gc.SelectedSpawn == i;
                float s = UiKit.Px(dead ? 16 : 11);
                var rect = new Rect(p.x - s / 2, p.y - s / 2, s, s);
                if (selected) UiKit.Rect(new Rect(rect.x - 3, rect.y - 3, rect.width + 6, rect.height + 6), Color.white);
                UiKit.Rect(rect, ok ? new Color(0.25f, 0.85f, 0.35f) : new Color(0.45f, 0.45f, 0.45f));
                UiKit.ShadowLabel(rect, "+", UiKit.Sized(UiKit.LabelCenter, dead ? 14 : 10));
                if (!ok && dead)
                {
                    var st = WarSession.State[sp.Region];
                    int sec = st.SpawnUnblockMs > now ? Mathf.CeilToInt((float)((st.SpawnUnblockMs - now) / 1000.0)) : 0;
                    if (sec > 0) UiKit.ShadowLabel(new Rect(p.x - 30, p.y + s / 2, 60, UiKit.Px(14)), $"{sec}초", slab, new Color(0.8f, 0.8f, 0.8f));
                }
                // 사망 중: 클릭해서 부활 거점 선택 (18.4)
                if (dead && GUI.Button(new Rect(rect.x - 4, rect.y - 4, rect.width + 8, rect.height + 8), GUIContent.none, GUIStyle.none))
                    _gc.SelectSpawn(i);
            }
        }

        void OnDestroy()
        {
            if (_minimap != null) Destroy(_minimap);
            s_lootVisible = false;
        }

        /// <summary>v8 부활 대기 화면 (18.4): 처치자, 남은 초, 거점(전체 맵에서 클릭 / 본진), 관전 대상(←/→), [타이틀로]</summary>
        void DrawRespawnPanel()
        {
            var d = GameSession.Death;
            var net = NetworkManager.Instance;
            int sec = d != null && net != null ? Mathf.Max(0, Mathf.CeilToInt((float)((d.RespawnAtMs - net.EstServerNow) / 1000.0))) : 0;
            float w = UiKit.Px(560), h = UiKit.Px(150);
            var r = new Rect((Screen.width - w) / 2, Screen.height - h - UiKit.Px(20), w, h);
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
                spawn = $"부활 위치: {WarSession.Label(sp.Region)} 거점" + (ok ? "" : "  <color=#ff8a80>(지금 사용 불가 → 본진)</color>");
            }
            else spawn = "부활 위치: 본진";
            GUI.Label(new Rect(r.x, r.y + UiKit.Px(46), w, UiKit.Px(24)), spawn + "   <color=#aaaaaa>(전체 맵에서 초록 거점 클릭)</color>", UiKit.Sized(UiKit.LabelCenter, 15));
            string spec = _gc.SpectateTarget == 0 ? "사망 지점" : _gc.NameOf(_gc.SpectateTarget);
            bool hasParty = _gc.Party != null && _gc.Party.InParty;
            GUI.Label(new Rect(r.x, r.y + UiKit.Px(72), w, UiKit.Px(24)), hasParty ? $"관전: {spec}   <color=#aaaaaa>(←/→ 파티원 전환)</color>" : "관전: 사망 지점", UiKit.Sized(UiKit.LabelCenter, 15));
            float bw = UiKit.Px(150), bh = UiKit.Px(38), by = r.yMax - bh - UiKit.Px(10);
            var btn = UiKit.Sized(UiKit.Button, 15);
            if (GUI.Button(new Rect(r.center.x - bw * 1.5f - UiKit.Px(10), by, bw, bh), "본진에서 부활", btn)) _gc.SelectSpawn(NetConst.SpawnPointBase);
            if (GUI.Button(new Rect(r.center.x - bw * 0.5f, by, bw, bh), _gc.ShowMinimap ? "지도 닫기 (M)" : "거점 고르기 (M)", btn)) _gc.ShowMinimap = !_gc.ShowMinimap;
            if (GUI.Button(new Rect(r.center.x + bw * 0.5f + UiKit.Px(10), by, bw, bh), "타이틀로", btn))
            {
                GameSession.Death = null;
                GameSession.TitleMessage = null;
                _gc.ReturnToTitle();
            }
        }
    }
}
