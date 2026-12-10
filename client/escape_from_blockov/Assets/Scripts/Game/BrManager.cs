using System;
using System.Collections.Generic;
using Blockov.Net;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v14 생존전 연출·입력·HUD (game-spec 26장). 생존전 방에 들어가면 GameController가 붙인다.
    ///  - 비행기: 경로를 따라 나는 상자 + 카메라가 비행기 아래 땅을 따라감. F(또는 Space·터치 점프)로 뛰어내리기
    ///  - 낙하: 낙하산 + 높이 연출(판정 없음), 착지는 SC_BR_LAND
    ///  - 자기장: 지금 원 = 파란 벽, 다음 원 = 흰 선. 전체 맵(M)에도 표시
    ///  - HUD: 상단 단계·남은 인원·자기장 시간, 원 밖 경고, 결과 창(순위·처치·피해·생존 시간)
    /// </summary>
    public sealed class BrManager : MonoBehaviour
    {
        const int RingSegments = 128;
        const float ZoneWallHeight = 4f;
        static readonly Color ZoneWallColor = new Color(0.25f, 0.55f, 1f);
        static readonly Color ZoneNextColor = new Color(0.95f, 0.95f, 1f);

        GameController _gc;
        GameObject _plane;              // 비행기 연출
        Transform _planeFollow;         // 카메라가 따라가는 비행기 아래 땅
        Transform[] _wall, _next;
        MaterialPropertyBlock _mpb;
        readonly Dictionary<uint, double> _remoteLandAt = new Dictionary<uint, double>();
        float _dropSentAt = -10f;
        byte _prevPhase = BrSession.PhaseLobby;

        void Awake()
        {
            _gc = GetComponent<GameController>();
            _mpb = new MaterialPropertyBlock();
            _plane = MakePlane();
            _plane.SetActive(false);
            _planeFollow = new GameObject("BrPlaneFollow").transform;
            _wall = MakeRing("BrZoneWall", ZoneWallColor);
            _next = MakeRing("BrZoneNext", ZoneNextColor);
        }

        void OnDestroy()
        {
            if (_plane != null) Destroy(_plane);
            if (_planeFollow != null) Destroy(_planeFollow.gameObject);
            if (_wall != null) foreach (var t in _wall) if (t != null) Destroy(t.gameObject);
            if (_next != null) foreach (var t in _next) if (t != null) Destroy(t.gameObject);
        }

        GameObject Prim(PrimitiveType type, string name, Color c, Transform parent)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            var col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);
            RuntimeMaterials.Apply(go);
            _mpb.SetColor("_BaseColor", c);
            _mpb.SetColor("_Color", c);
            var r = go.GetComponent<Renderer>();
            r.SetPropertyBlock(_mpb);
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            if (parent != null) go.transform.SetParent(parent, false);
            return go;
        }

        GameObject MakePlane()
        {
            var root = new GameObject("BrPlane");
            var body = Prim(PrimitiveType.Cube, "Body", new Color(0.55f, 0.6f, 0.5f), root.transform);
            body.transform.localScale = new Vector3(2.2f, 2.2f, 14f);
            var wing = Prim(PrimitiveType.Cube, "Wing", new Color(0.45f, 0.5f, 0.42f), root.transform);
            wing.transform.localScale = new Vector3(18f, 0.4f, 3f);
            var tail = Prim(PrimitiveType.Cube, "Tail", new Color(0.45f, 0.5f, 0.42f), root.transform);
            tail.transform.localPosition = new Vector3(0, 1.5f, -6f);
            tail.transform.localScale = new Vector3(0.4f, 3f, 2f);
            return root;
        }

        Transform[] MakeRing(string name, Color c)
        {
            var arr = new Transform[RingSegments];
            for (int i = 0; i < RingSegments; i++)
            {
                var go = Prim(PrimitiveType.Cube, name, c, null);
                go.SetActive(false);
                arr[i] = go.transform;
            }
            return arr;
        }

        static void PlaceRing(Transform[] ring, Vector2 c, float r, float height, float thick, bool show)
        {
            if (!show || r < 0.5f)
            {
                foreach (var t in ring) if (t.gameObject.activeSelf) t.gameObject.SetActive(false);
                return;
            }
            int n = ring.Length;
            float seg = 2f * Mathf.PI * r / n * 1.05f;
            for (int i = 0; i < n; i++)
            {
                float a = (i + 0.5f) / n * Mathf.PI * 2f;
                var t = ring[i];
                if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
                t.position = new Vector3(c.x + Mathf.Cos(a) * r, height * 0.5f, c.y + Mathf.Sin(a) * r);
                t.rotation = Quaternion.Euler(0, -a * Mathf.Rad2Deg, 0);
                t.localScale = new Vector3(thick, height, seg);
            }
        }

        ////////////////////////////////////////////////////////////////
        // 매 프레임
        ////////////////////////////////////////////////////////////////
        void Update()
        {
            var net = NetworkManager.Instance;
            if (net == null || _gc == null) return;
            double now = net.EstServerNow;

            // 비행기
            bool planeVisible = BrSession.PlaneKnown && (BrSession.Phase == BrSession.PhasePlane || BrSession.Phase == BrSession.PhaseRunning)
                                && now < BrSession.PlaneEndMs + 3000;
            if (_plane.activeSelf != planeVisible) _plane.SetActive(planeVisible);
            if (planeVisible)
            {
                var p = BrSession.PlanePos(now);
                var d = BrSession.PlaneB - BrSession.PlaneA;
                _plane.transform.position = new Vector3(p.x, BrSession.PlaneHeight, p.y);
                if (d.sqrMagnitude > 1f) _plane.transform.rotation = Quaternion.LookRotation(new Vector3(d.x, 0, d.y));
                _planeFollow.position = new Vector3(p.x, 0, p.y);
            }

            // 비행기 안: 뛰어내리기 입력 (F · Space · 터치 점프)
            if (BrSession.InPlane)
            {
                bool drop = false;
#if ENABLE_INPUT_SYSTEM
                var kb = UnityEngine.InputSystem.Keyboard.current;
                if (kb != null && (kb.fKey.wasPressedThisFrame || kb.spaceKey.wasPressedThisFrame)) drop = true;
#endif
                if (TouchControls.Active && TouchControls.Instance.ConsumeJump()) drop = true;
                if (drop && now >= BrSession.StartMs && Time.time - _dropSentAt > 1f)
                {
                    _dropSentAt = Time.time;
                    net.Send(new PacketWriter(PacketType.CS_BR_DROP));
                }
                if (_gc.Rig != null && _gc.Rig.Target != _planeFollow) { _gc.Rig.Target = _planeFollow; _gc.Rig.SnapTo(_planeFollow.position); }
            }

            // 낙하 높이 연출
            if (_gc.LocalView != null)
                _gc.LocalView.AirLift = BrSession.Falling ? FallLift(BrSession.LandAtMs, now) : 0f;
            foreach (var kv in _remoteLandAt)
                if (_gc.Remotes.TryGetValue(kv.Key, out var rc) && rc != null) rc.AirLift = FallLift(kv.Value, now);

            // 자기장
            bool zone = BrSession.ZoneActive && BrSession.Phase != BrSession.PhaseLobby;
            BrSession.ZoneAt(now, out var zc, out var zr);
            PlaceRing(_wall, zc, zr, ZoneWallHeight, 0.35f, zone);
            PlaceRing(_next, BrSession.ZoneN, BrSession.ZoneNR, 0.15f, 0.25f, zone && BrSession.ZoneNR < zr - 0.5f);
        }

        static float FallLift(double landAt, double now)
        {
            float k = Mathf.Clamp01((float)((landAt - now) / 1000.0) / Mathf.Max(0.1f, BrSession.FallSeconds));
            return BrSession.FallHeight * k;
        }

        ////////////////////////////////////////////////////////////////
        // 패킷 (GameController에서)
        ////////////////////////////////////////////////////////////////
        public void OnState(PacketReader r)
        {
            BrSession.ReadState(r);
            if (BrSession.Phase == BrSession.PhaseLobby && _prevPhase != BrSession.PhaseLobby)
            {
                // 판이 끝나고 대기실로: 결과·비행 정보 정리 (내 캐릭터는 SC_RESPAWN으로 대기실에 선다)
                BrSession.PlaneKnown = false;
                BrSession.HasResult = BrSession.ResultPanelOpen = false;
                BrSession.Stage = NetConst.ZoneNone;
            }
            _prevPhase = BrSession.Phase;
        }

        public void OnStart(PacketReader r)
        {
            BrSession.ReadStart(r);
            BrSession.InPlane = true;
            BrSession.Falling = false;
            BrSession.HasResult = BrSession.ResultPanelOpen = false;
            _remoteLandAt.Clear();
            _dropSentAt = -10f;
            _gc.ClearRemotes();
            if (_gc.Local != null) { _gc.Local.Falling = false; _gc.Local.InputEnabled = false; }
            if (_gc.LocalView != null) { _gc.LocalView.SetParachute(false); _gc.LocalView.gameObject.SetActive(false); }
            _gc.ShowMinimap = false;
            var p = BrSession.PlaneA;
            _planeFollow.position = new Vector3(p.x, 0, p.y);
            if (_gc.Rig != null) { _gc.Rig.Target = _planeFollow; _gc.Rig.SnapTo(_planeFollow.position); }
        }

        public void OnDrop(PacketReader r)
        {
            uint id = r.ReadUInt32();
            float x = r.ReadFloat(), z = r.ReadFloat();
            uint landAt = r.ReadUInt32();
            var net = NetworkManager.Instance;
            double now = net != null ? net.EstServerNow : 0;
            double land = now + (int)(landAt - (uint)(long)now);
            if (id == GameSession.MyPlayerId)
            {
                BrSession.InPlane = false;
                BrSession.Falling = true;
                BrSession.LandAtMs = land;
                if (_gc.LocalView != null)
                {
                    _gc.LocalView.gameObject.SetActive(true);
                    _gc.LocalView.SetParachute(true);
                }
                if (_gc.Local != null)
                {
                    _gc.Local.Falling = true;
                    _gc.Local.Teleport(x, z);
                    _gc.Local.InputEnabled = true;
                }
                if (_gc.Rig != null && _gc.LocalView != null) { _gc.Rig.Target = _gc.LocalView.transform; _gc.Rig.SnapTo(_gc.LocalView.transform.position); }
                return;
            }
            _remoteLandAt[id] = land;
            if (_gc.Remotes.TryGetValue(id, out var rc) && rc != null) rc.SetParachute(true);
        }

        public void OnLand(PacketReader r)
        {
            uint id = r.ReadUInt32();
            float x = r.ReadFloat(), z = r.ReadFloat();
            r.ReadByte();
            if (id == GameSession.MyPlayerId)
            {
                BrSession.Falling = false;
                if (_gc.Local != null) { _gc.Local.Falling = false; _gc.Local.Teleport(x, z); }
                if (_gc.LocalView != null) { _gc.LocalView.AirLift = 0f; _gc.LocalView.SetParachute(false); _gc.LocalView.PlayLand(); }
                return;
            }
            _remoteLandAt.Remove(id);
            if (_gc.Remotes.TryGetValue(id, out var rc) && rc != null)
            {
                rc.AirLift = 0f;
                rc.SetParachute(false);
                rc.PlayLand();
            }
        }

        public void OnZone(PacketReader r) => BrSession.ReadZone(r);

        public void OnResult(PacketReader r)
        {
            BrSession.ReadResult(r);
            if (BrSession.Rank == 1) SoundManager.Play(SoundManager.Kill);
            if (_gc.Local != null && BrSession.Rank == 1) _gc.Local.InputEnabled = false;
        }

        /// <summary>SC_CREATE_CHARACTERS: 낙하 중으로 보이는 원격 캐릭터 (착지 시각을 모르면 낙하 시간의 절반으로)</summary>
        public void OnRemoteCreated(CharacterView rc, uint id, bool falling)
        {
            rc.SetParachute(falling);
            if (!falling) { rc.AirLift = 0f; _remoteLandAt.Remove(id); return; }
            if (!_remoteLandAt.ContainsKey(id))
            {
                var net = NetworkManager.Instance;
                _remoteLandAt[id] = (net != null ? net.EstServerNow : 0) + BrSession.FallSeconds * 500.0;
            }
        }

        /// <summary>대기실 부활 (SC_RESPAWN)</summary>
        public void OnRespawned()
        {
            BrSession.InPlane = BrSession.Falling = false;
            if (_gc.LocalView != null) { _gc.LocalView.gameObject.SetActive(true); _gc.LocalView.AirLift = 0f; _gc.LocalView.SetParachute(false); }
            if (_gc.Local != null) _gc.Local.Falling = false;
        }

        ////////////////////////////////////////////////////////////////
        // HUD (GameHUD.OnGUI에서)
        ////////////////////////////////////////////////////////////////
        public void OnHudGUI(Camera cam)
        {
            var net = NetworkManager.Instance;
            if (net == null || _gc.LocalView == null) return;
            double now = net.EstServerNow;
            float w = Screen.width;
            var big = UiKit.Sized(UiKit.LabelCenter, 20);
            var mid = UiKit.Sized(UiKit.LabelCenter, 16);

            // 상단 가운데: 단계 · 인원 · 자기장
            string line1, line2 = null;
            switch (BrSession.Phase)
            {
                case BrSession.PhaseLobby:
                    line1 = $"<b>생존전 대기실</b>   {BrSession.Alive} / {BrSession.Total}명";
                    line2 = BrSession.PhaseEndMs > 0 ? $"시작까지 <b>{BrSession.SecondsUntil(BrSession.PhaseEndMs)}초</b>  <color=#aaaaaa>(빈자리는 봇이 채웁니다 · 여기서는 피해가 없습니다)</color>"
                                                     : "<color=#aaaaaa>사람을 기다리는 중...</color>";
                    break;
                case BrSession.PhaseEnd:
                    line1 = "<b>판 종료</b>";
                    line2 = $"대기실까지 {BrSession.SecondsUntil(BrSession.PhaseEndMs)}초";
                    break;
                default:
                    line1 = $"생존 <b>{BrSession.Alive}</b> / {BrSession.Total}";
                    if (BrSession.ZoneActive)
                    {
                        int stage = BrSession.Stage + 1;
                        if (now < BrSession.ShrinkStartMs) line2 = $"자기장 {stage}단계 · 줄어들기까지 <b>{BrSession.SecondsUntil(BrSession.ShrinkStartMs)}초</b>";
                        else if (now < BrSession.ShrinkEndMs) line2 = $"<color=#9ec5ff>자기장 {stage}단계 줄어드는 중 · {BrSession.SecondsUntil(BrSession.ShrinkEndMs)}초</color>";
                        else line2 = $"자기장 {stage}단계";
                    }
                    else if (BrSession.PlaneKnown) line2 = "<color=#aaaaaa>자기장은 낙하가 끝나면 공지됩니다</color>";
                    break;
            }
            float bw = UiKit.Px(560), bh = UiKit.Px(line2 != null ? 58 : 34);
            var banner = new Rect((w - bw) / 2, UiKit.Px(10), bw, bh);
            UiKit.Panel(banner, 0.5f);
            UiKit.ShadowLabel(new Rect(banner.x, banner.y + UiKit.Px(3), bw, UiKit.Px(28)), line1, big);
            if (line2 != null) UiKit.ShadowLabel(new Rect(banner.x, banner.y + UiKit.Px(30), bw, UiKit.Px(24)), line2, mid);

            // 비행기 안: 뛰어내리기 안내
            if (BrSession.InPlane)
            {
                bool flying = now >= BrSession.StartMs;
                int left = BrSession.SecondsUntil(BrSession.StartMs + (BrSession.PlaneEndMs - BrSession.StartMs) * 0.9);
                string t = flying ? $"<b><color=#f2c94c>F</color></b> 뛰어내리기   <color=#aaaaaa>(자동 낙하까지 {left}초 · 전체 맵 M으로 경로 확인)</color>"
                                  : "이륙 준비 중...";
                var pr = new Rect((w - UiKit.Px(620)) / 2, Screen.height * 0.72f, UiKit.Px(620), UiKit.Px(46));
                UiKit.Panel(pr, 0.6f);
                UiKit.ShadowLabel(pr, t, UiKit.Sized(UiKit.LabelCenter, 22));
            }
            else if (BrSession.Falling)
            {
                var pr = new Rect((w - UiKit.Px(420)) / 2, Screen.height * 0.72f, UiKit.Px(420), UiKit.Px(40));
                UiKit.Panel(pr, 0.5f);
                UiKit.ShadowLabel(pr, $"낙하 중 · WASD로 방향   <color=#aaaaaa>착지까지 {BrSession.SecondsUntil(BrSession.LandAtMs)}초</color>", UiKit.Sized(UiKit.LabelCenter, 18));
            }

            // 자기장 밖 경고 + 안전지대 방향
            if (BrSession.ZoneActive && !_gc.LocalDead && !BrSession.InPlane && BrSession.Phase != BrSession.PhaseLobby)
            {
                var me = _gc.LocalView.PosXZ;
                BrSession.ZoneAt(now, out var zc, out var zr);
                float dist = (me - zc).magnitude;
                if (dist > zr && !BrSession.Falling)
                {
                    float a = 0.25f + 0.15f * Mathf.Sin(Time.time * 6f);
                    var red = new Color(1f, 0.15f, 0.1f, a);
                    float t = UiKit.Px(14);
                    UiKit.Rect(new Rect(0, 0, w, t), red);
                    UiKit.Rect(new Rect(0, Screen.height - t, w, t), red);
                    UiKit.Rect(new Rect(0, 0, t, Screen.height), red);
                    UiKit.Rect(new Rect(w - t, 0, t, Screen.height), red);
                    UiKit.ShadowLabel(new Rect(0, banner.yMax + UiKit.Px(6), w, UiKit.Px(28)),
                        $"<b>자기장 밖!</b>  초당 {BrSession.Dps:0.#} 피해 · 안전지대까지 {Mathf.CeilToInt(dist - zr)}m", UiKit.Sized(UiKit.LabelCenter, 20), new Color(1f, 0.55f, 0.5f));
                }
                if (cam != null && (me - BrSession.ZoneN).magnitude > BrSession.ZoneNR)
                    GameHUD.DrawOffscreenArrow(cam, BrSession.ZoneN, ZoneWallColor, "안전지대", me);
            }

            // 결과 창
            if (BrSession.HasResult && BrSession.ResultPanelOpen) DrawResult();
            else if (_gc.LocalDead && BrSession.Phase != BrSession.PhaseLobby) DrawSpectateBar();
        }

        void DrawResult()
        {
            float pw = Mathf.Min(UiKit.Px(520), Screen.width - 20), ph = UiKit.Px(250);
            var r = new Rect((Screen.width - pw) / 2, (Screen.height - ph) / 2, pw, ph);
            UiKit.Panel(r, 0.85f);
            bool win = BrSession.Rank == 1;
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(14), pw, UiKit.Px(56)),
                win ? "<b>최후의 1인!</b>" : $"<b>#{BrSession.Rank}</b> <size={UiKit.Px(22)}>/ {BrSession.ResultTotal}</size>",
                UiKit.Sized(UiKit.LabelCenter, 44), win ? new Color(1f, 0.85f, 0.3f) : Color.white);
            int sec = (int)(BrSession.SurviveMs / 1000);
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(84), pw, UiKit.Px(28)),
                $"처치 <b>{BrSession.ResultKills}</b>    피해 <b>{BrSession.ResultDamage}</b>    생존 <b>{sec / 60}:{sec % 60:00}</b>", UiKit.Sized(UiKit.LabelCenter, 20));
            string killer = win ? "" : (BrSession.KillerId != 0 ? $"처치자 {BrSession.KillerName}" : "자기장·이탈");
            if (!win) UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(116), pw, UiKit.Px(24)), $"<color=#ff9a8a>{killer}</color>", UiKit.Sized(UiKit.LabelCenter, 17));
            UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(146), pw, UiKit.Px(22)), "<color=#aaaaaa>판이 끝나면 모두 대기실로 돌아갑니다</color>", UiKit.Sized(UiKit.LabelCenter, 14));
            float bw = (pw - UiKit.Px(40)) / 2, bh = UiKit.Px(46), by = r.yMax - bh - UiKit.Px(14);
            if (GUI.Button(new Rect(r.x + UiKit.Px(14), by, bw, bh), win ? "닫기" : "관전하기", UiKit.Sized(UiKit.Button, 18)))
                BrSession.ResultPanelOpen = false;
            if (GUI.Button(new Rect(r.x + UiKit.Px(26) + bw, by, bw, bh), "타이틀로", UiKit.Sized(UiKit.Button, 18)))
            {
                GameSession.Death = null;
                GameSession.TitleMessage = null;
                _gc.ReturnToTitle();
            }
        }

        void DrawSpectateBar()
        {
            float pw = Mathf.Min(UiKit.Px(560), Screen.width - 20), ph = UiKit.Px(64);
            var r = new Rect((Screen.width - pw) / 2, Screen.height - ph - UiKit.Px(14), pw, ph);
            UiKit.Panel(r, 0.75f);
            string spec = _gc.SpectateTarget == 0 ? "사망 지점" : _gc.NameOf(_gc.SpectateTarget);
            GUI.Label(new Rect(r.x + UiKit.Px(14), r.y, pw * 0.6f, ph), $"관전: <b>{spec}</b>  <color=#aaaaaa>(←/→ 다른 사람)</color>", UiKit.Sized(UiKit.Label, 17));
            float bh = UiKit.Px(40), by = r.y + (ph - bh) / 2;
            if (BrSession.HasResult && GUI.Button(new Rect(r.xMax - UiKit.Px(290), by, UiKit.Px(130), bh), "내 결과", UiKit.Sized(UiKit.Button, 16)))
                BrSession.ResultPanelOpen = true;
            if (GUI.Button(new Rect(r.xMax - UiKit.Px(150), by, UiKit.Px(136), bh), "타이틀로", UiKit.Sized(UiKit.Button, 16)))
            {
                GameSession.Death = null;
                GameSession.TitleMessage = null;
                _gc.ReturnToTitle();
            }
        }

        /// <summary>전체 맵 위 자기장 원·비행 경로 (GameHUD.DrawMinimap의 GUI.BeginClip 안에서). toLocal = 월드 → 클립 좌표, pxPerM = 1m의 화면 픽셀</summary>
        public void DrawMapOverlay(Func<Vector2, Vector2> toLocal, float pxPerM)
        {
            var net = NetworkManager.Instance;
            if (net == null || Event.current.type != EventType.Repaint) return;
            double now = net.EstServerNow;
            if (BrSession.ZoneActive && BrSession.Phase != BrSession.PhaseLobby)
            {
                BrSession.ZoneAt(now, out var zc, out var zr);
                DrawCircle(toLocal(zc), zr * pxPerM, ZoneWallColor, 3f);
                if (BrSession.ZoneNR < zr - 0.5f) DrawCircle(toLocal(BrSession.ZoneN), BrSession.ZoneNR * pxPerM, ZoneNextColor, 2f);
            }
            if (BrSession.PlaneKnown && (BrSession.InPlane || now < BrSession.PlaneEndMs))
            {
                var a = toLocal(BrSession.PlaneA);
                var b = toLocal(BrSession.PlaneB);
                int n = Mathf.Clamp(Mathf.RoundToInt((b - a).magnitude / 8f), 2, 400);
                var col = new Color(1f, 0.85f, 0.3f, 0.8f);
                for (int i = 0; i <= n; i += 2)
                {
                    var p = Vector2.Lerp(a, b, (float)i / n);
                    UiKit.Rect(new Rect(p.x - 1.5f, p.y - 1.5f, 3, 3), col);
                }
                var pp = toLocal(BrSession.PlanePos(now));
                UiKit.Rect(new Rect(pp.x - 6, pp.y - 6, 12, 12), new Color(0, 0, 0, 0.8f));
                UiKit.Rect(new Rect(pp.x - 5, pp.y - 5, 10, 10), new Color(1f, 0.85f, 0.3f));
            }
        }

        static void DrawCircle(Vector2 c, float r, Color col, float dot)
        {
            if (r < 1f) { UiKit.Rect(new Rect(c.x - dot, c.y - dot, dot * 2, dot * 2), col); return; }
            int n = Mathf.Clamp(Mathf.RoundToInt(r * 2f * Mathf.PI / 5f), 24, 720);
            for (int i = 0; i < n; i++)
            {
                float a = (float)i / n * Mathf.PI * 2f;
                UiKit.Rect(new Rect(c.x + Mathf.Cos(a) * r - dot / 2, c.y + Mathf.Sin(a) * r - dot / 2, dot, dot), col);
            }
        }
    }
}
