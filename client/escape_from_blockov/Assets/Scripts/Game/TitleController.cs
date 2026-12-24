using Blockov.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Blockov.Game
{
    /// <summary>
    /// Title 씬 (빌드 0, game-spec 19.11). 씬이 열리면 서버에 먼저 접속만 해 둔다(진영 인원 조회·파티 로비).
    ///  - 메인: 조작법 + 이름 → [솔로] / [파티]
    ///  - 솔로 → 진영 선택(들어갈 때 1번 받은 진영별 인원 표시, 시작 순간과 다를 수 있음) → [시작]
    ///  - 파티 → [파티 만들기] 4칸 + 초대 코드 + 빈칸 [봇 추가] + (파티장) 내보내기·[시작] → 진영 선택
    ///          [코드로 참가] 코드 입력 → 파티장이 시작할 때까지 대기
    ///  - 파티장이 나가면 다음 사람이 파티장. 시작은 고른 진영에 파티 사람 전원 자리가 있어야 한다
    /// </summary>
    public sealed class TitleController : MonoBehaviour
    {
        public const string ArenaScene = "TestArena";
        const string PrefName = "blockov.name";
        const string PrefTeam = "blockov.team";

        enum Screen_ { Main, SoloTeam, PartyMenu, Lobby, LobbyTeam }

        struct LobbySlot { public byte Kind; public string Name; }

        Screen_ _screen = Screen_.Main;
        string _name = "";
        byte _team;
        string _code = "";
        bool _loading;
        float _connectStart;
        string _message;            // 화면 아래 알림 (로비 결과 등)
        float _messageTime = -10f;

        // 진영 인원 (SC_TEAM_COUNT, 진영 선택 화면에 들어갈 때 1번 요청)
        int _countL = -1, _countR = -1;

        // 로비 (SC_LOBBY_INFO)
        bool _inLobby;
        string _lobbyCode = "";
        int _leaderSlot, _mySlot;
        readonly LobbySlot[] _slots = new LobbySlot[NetConst.LobbySlots];
        bool _starting;             // 파티장이 시작을 보냄 → 결과 대기

        bool IsLeader => _inLobby && _leaderSlot == _mySlot;

        void Start()
        {
            try { _name = PlayerPrefs.GetString(PrefName, ""); } catch { _name = ""; }
            if (string.IsNullOrEmpty(_name)) _name = GameSession.RequestedName ?? "";
            try { _team = (byte)Mathf.Clamp(PlayerPrefs.GetInt(PrefTeam, 0), 0, 1); } catch { _team = 0; }

            var net = NetworkManager.Instance;
            if (net != null)
            {
                // 게임에서 돌아온 경우 연결이 남아 있으면 정리 (구독 전에 해서 오류 메시지가 뜨지 않게)
                if (net.CurrentState != NetworkManager.State.Disconnected) net.Disconnect("return to title");
                net.HoldDispatch = false;
                net.EnterGameReceived += OnEnterGame;
                net.StateChanged += OnStateChanged;
                net.PacketReceived += OnPacket;
                Connect();
            }
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        void OnDestroy()
        {
            var net = NetworkManager.Instance;
            if (net == null) return;
            net.EnterGameReceived -= OnEnterGame;
            net.StateChanged -= OnStateChanged;
            net.PacketReceived -= OnPacket;
        }

        void Connect()
        {
            var net = NetworkManager.Instance;
            if (net == null || net.CurrentState != NetworkManager.State.Disconnected) return;
            _connectStart = Time.unscaledTime;
            net.ConnectTitle();
        }

        bool Connected => NetworkManager.Instance != null && NetworkManager.Instance.CurrentState == NetworkManager.State.Title;

        void Notify(string text) { _message = text; _messageTime = Time.unscaledTime; }

        void Update()
        {
            WebTextInput.Poll();
#if ENABLE_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null && !WebTextInput.IsOpen)
            {
                if (kb.enterKey.wasPressedThisFrame)
                {
                    if (_screen == Screen_.Main) StartBr();      // v14: Enter = 생존전
                    else if (_screen == Screen_.SoloTeam) StartSolo();
                }
                if (kb.escapeKey.wasPressedThisFrame) Back();
            }
#endif
        }

        ////////////////////////////////////////////////////////////////
        // 동작
        ////////////////////////////////////////////////////////////////
        static void SendTitle(PacketWriter w) { if (NetworkManager.Instance != null) NetworkManager.Instance.SendTitle(w); }

        string CleanName()
        {
            _name = (_name ?? "").Trim();
            if (_name.Length > NetConst.NameLength) _name = _name.Substring(0, NetConst.NameLength);
            try { PlayerPrefs.SetString(PrefName, _name); PlayerPrefs.Save(); } catch { }
            GameSession.RequestedName = _name;
            return _name;
        }

        void RequestCounts()
        {
            _countL = _countR = -1;
            SendTitle(new PacketWriter(PacketType.CS_TEAM_COUNT_REQ));
        }

        void GoSolo()
        {
            if (!Connected) return;
            CleanName();
            _screen = Screen_.SoloTeam;
            GameSession.TitleMessage = null;
            RequestCounts();
        }

        void StartSolo()
        {
            var net = NetworkManager.Instance;
            if (!Connected || _loading) return;
            try { PlayerPrefs.SetInt(PrefTeam, _team); PlayerPrefs.Save(); } catch { }
            GameSession.RequestedTeam = _team;
            GameSession.RequestedPartyMode = PartyMode.Solo;
            GameSession.RequestedMode = NetConst.ModeWar;
            GameSession.TitleMessage = null;
            net.EnterGame(CleanName(), _team, NetConst.ModeWar);
        }

        /// <summary>v14 생존전 솔로 입장 (game-spec 26.1): 대기실이 열린 생존전 방으로 바로</summary>
        void StartBr()
        {
            var net = NetworkManager.Instance;
            if (!Connected || _loading) return;
            GameSession.RequestedTeam = 0;
            GameSession.RequestedPartyMode = PartyMode.Solo;
            GameSession.RequestedMode = NetConst.ModeBr;
            GameSession.TitleMessage = null;
            net.EnterGame(CleanName(), 0, NetConst.ModeBr);
        }

        void CreateLobby()
        {
            if (!Connected) return;
            SendTitle(new PacketWriter(PacketType.CS_LOBBY_CREATE).WriteUInt32(NetConst.ProtocolVersion).WriteName(CleanName()));
        }

        void JoinLobby()
        {
            if (!Connected) return;
            _code = (_code ?? "").Trim().ToUpperInvariant();
            if (_code.Length != NetConst.PartyCodeLength) { Notify("파티 코드 6자를 입력하세요."); return; }
            var w = new PacketWriter(PacketType.CS_LOBBY_JOIN).WriteUInt32(NetConst.ProtocolVersion).WriteName(CleanName());
            var code = new byte[NetConst.PartyCodeLength];
            for (int i = 0; i < code.Length; i++) code[i] = (byte)_code[i];
            w.WriteFixedBytes(code, NetConst.PartyCodeLength);
            SendTitle(w);
        }

        void LeaveLobby()
        {
            if (_inLobby) SendTitle(new PacketWriter(PacketType.CS_LOBBY_LEAVE));
            _inLobby = false;
            _starting = false;
            _screen = Screen_.PartyMenu;
        }

        void StartLobby()
        {
            if (!IsLeader || _starting) return;
            try { PlayerPrefs.SetInt(PrefTeam, _team); PlayerPrefs.Save(); } catch { }
            GameSession.RequestedTeam = _team;
            GameSession.RequestedPartyMode = PartyMode.Create;
            _starting = true;
            SendTitle(new PacketWriter(PacketType.CS_LOBBY_START).WriteByte(_team));
        }

        void Back()
        {
            switch (_screen)
            {
                case Screen_.SoloTeam: _screen = Screen_.Main; break;
                case Screen_.PartyMenu: _screen = Screen_.Main; break;
                case Screen_.Lobby: LeaveLobby(); break;
                case Screen_.LobbyTeam: _screen = Screen_.Lobby; _starting = false; break;
            }
        }

        ////////////////////////////////////////////////////////////////
        // 패킷
        ////////////////////////////////////////////////////////////////
        void OnPacket(PacketReader r)
        {
            switch (r.Type)
            {
                case PacketType.SC_TEAM_COUNT:
                    _countL = r.ReadUInt16();
                    _countR = r.ReadUInt16();
                    break;
                case PacketType.SC_LOBBY_INFO:
                {
                    var code = new char[NetConst.PartyCodeLength];
                    int len = 0;
                    for (int i = 0; i < code.Length; i++) { byte b = r.ReadByte(); if (b != 0) code[len++] = (char)b; }
                    _lobbyCode = new string(code, 0, len);
                    _leaderSlot = r.ReadByte();
                    _mySlot = r.ReadByte();
                    for (int i = 0; i < NetConst.LobbySlots; i++) _slots[i] = new LobbySlot { Kind = r.ReadByte(), Name = r.ReadName() };
                    _inLobby = true;
                    if (_screen != Screen_.LobbyTeam || !IsLeader) _screen = Screen_.Lobby;
                    break;
                }
                case PacketType.SC_LOBBY_RESULT:
                {
                    var code = (LobbyResult)r.ReadByte();
                    _starting = false;
                    switch (code)
                    {
                        case LobbyResult.Ok: break;
                        case LobbyResult.NotFound: Notify("파티 코드를 찾을 수 없습니다."); if (_screen == Screen_.Lobby && !_inLobby) _screen = Screen_.PartyMenu; break;
                        case LobbyResult.Full: Notify("파티가 가득 찼습니다 (최대 4명)."); break;
                        case LobbyResult.NoPermission: Notify("파티장만 할 수 있습니다."); break;
                        case LobbyResult.TeamFull:
                            Notify($"{GameSession.TeamName(_team)}에 파티 인원만큼 자리가 없습니다. 다른 진영을 고르세요.");
                            if (IsLeader) { _screen = Screen_.LobbyTeam; RequestCounts(); }
                            break;
                        case LobbyResult.Kicked: Notify("파티장이 파티에서 내보냈습니다."); _inLobby = false; _screen = Screen_.PartyMenu; break;
                        case LobbyResult.Version: Notify("클라이언트 버전이 서버와 다릅니다. 페이지를 새로고침해 주세요."); break;
                        case LobbyResult.Started: Notify("이미 시작한 파티입니다."); break;
                    }
                    break;
                }
            }
        }

        void OnEnterGame(PacketReader r, EnterResult result)
        {
            if (result != EnterResult.Ok)
            {
                string team = GameSession.TeamName(GameSession.RequestedTeam);
                string other = GameSession.TeamName((byte)(1 - GameSession.RequestedTeam));
                Notify(result switch
                {
                    EnterResult.ServerFull => "서버가 가득 찼습니다. 잠시 후 다시 시도해 주세요.",
                    EnterResult.VersionMismatch => "클라이언트 버전이 서버와 다릅니다. 페이지를 새로고침해 주세요.",
                    EnterResult.InvalidName => "사용할 수 없는 이름입니다.",
                    EnterResult.TeamLocked => $"{team}이 가득 찼습니다. 잠시 후 다시 시도하거나 {other}으로 입장하세요.",
                    EnterResult.MatchRunning => "생존전 판이 모두 진행 중입니다. 잠시 후 다시 시도해 주세요.",
                    _ => "입장 실패: " + result,
                });
                if (result == EnterResult.TeamLocked) RequestCounts();
                return;
            }
            GameSession.ReadEnter(r);
            GameSession.EnterRealtime = Time.realtimeSinceStartup;
            _loading = true;
            SceneManager.LoadSceneAsync(ArenaScene);
        }

        void OnStateChanged(NetworkManager.State s)
        {
            if (s == NetworkManager.State.Disconnected && !_loading)
            {
                _inLobby = false;
                _starting = false;
                if (_screen != Screen_.Main) _screen = Screen_.Main;
                if (GameSession.TitleMessage == null)
                {
                    var net = NetworkManager.Instance;
                    GameSession.TitleMessage = "서버에 연결할 수 없습니다." + (net != null && !string.IsNullOrEmpty(net.LastError) ? $"\n({net.LastError})" : "");
                }
            }
            if (s == NetworkManager.State.Title) GameSession.TitleMessage = null;
        }

        ////////////////////////////////////////////////////////////////
        // 화면
        ////////////////////////////////////////////////////////////////
        void OnGUI()
        {
            UiKit.Begin();
            float w = Screen.width, h = Screen.height;
            UiKit.Rect(new Rect(0, 0, w, h), new Color(0.07f, 0.08f, 0.11f, 1f));

            // 세로가 짧은 화면(가로 모드 휴대폰): 조작법 표 대신 한 줄, 제목·여백을 줄인다 (19.10)
            _compact = h < UiKit.Px(800) + 40 || Application.isMobilePlatform;
            float y = _compact ? UiKit.Px(10) : h * 0.1f;
            var titleStyle = new GUIStyle(UiKit.Title) { fontSize = Mathf.Min(UiKit.Title.fontSize, Mathf.RoundToInt(w / 14f)) };
            if (_compact) titleStyle.fontSize = Mathf.RoundToInt(titleStyle.fontSize * 0.7f);
            UiKit.ShadowLabel(new Rect(0, y, w, UiKit.Px(_compact ? 56 : 80)), "ESCAPE FROM BLOCKOV", titleStyle, new Color(0.95f, 0.8f, 0.3f));
            y += UiKit.Px(_compact ? 58 : 84);
            GUI.Label(new Rect(0, y, w, UiKit.Px(30)), "2.5D 100인 생존전 · 비행기에서 뛰어내려 줄어드는 자기장 속 최후의 1인이 되세요", UiKit.Sized(UiKit.LabelCenter, 18));
            y += UiKit.Px(_compact ? 36 : 50);

            float fw = Mathf.Min(UiKit.Px(460), w - 40);
            float left = w * 0.5f - fw / 2;
            GUI.enabled = !_loading && !WebTextInput.IsOpen;
            switch (_screen)
            {
                case Screen_.Main: DrawMain(left, y, fw); break;
                case Screen_.SoloTeam: DrawTeamSelect(left, y, fw, false); break;
                case Screen_.PartyMenu: DrawPartyMenu(left, y, fw); break;
                case Screen_.Lobby: DrawLobby(left, y, fw); break;
                case Screen_.LobbyTeam: DrawTeamSelect(left, y, fw, true); break;
            }
            GUI.enabled = true;

            DrawStatus(_compact ? h - UiKit.Px(110) : h - UiKit.Px(120));
            DrawTooltip();

            var net = NetworkManager.Instance;
            var small = UiKit.Sized(UiKit.Label, 14);
            small.normal.textColor = new Color(1, 1, 1, 0.4f);
            GUI.Label(new Rect(UiKit.Px(10), h - UiKit.Px(28), w, UiKit.Px(24)),
                $"server: {(net != null ? net.ServerUrl : "-")}   protocol v{NetConst.ProtocolVersion}", small);
        }

        // 마우스를 올린 버튼의 설명 (GUIContent.tooltip)
        // v10 (20.1): GUI.tooltip은 버튼이 사라지거나 마우스가 캔버스를 벗어나도 남는 일이 있어서,
        // 이번 Repaint에서 마우스가 실제로 올라가 있는 버튼의 설명만 직접 모은다
        string _hoverTip;
        bool TipButton(Rect r, string text, string tip, GUIStyle style)
        {
            if (Event.current.type == EventType.Repaint && GUI.enabled && r.Contains(Event.current.mousePosition)) _hoverTip = tip;
            return GUI.Button(r, text, style);
        }

        void DrawTooltip()
        {
            string tip = _hoverTip;
            if (Event.current.type == EventType.Repaint) _hoverTip = null;
            if (string.IsNullOrEmpty(tip) || Application.isMobilePlatform) return;     // 터치에는 마우스 올리기가 없다
            if (_tipScreen != _screen) { _tipScreen = _screen; return; }               // 화면이 바뀐 직후의 이전 툴팁은 버림
            if (Event.current.type == EventType.MouseDown) return;
            var style = new GUIStyle(UiKit.Sized(UiKit.Label, 15)) { wordWrap = true };
            float tw = Mathf.Min(UiKit.Px(360), Screen.width - 20);
            float th = style.CalcHeight(new GUIContent(tip), tw - UiKit.Px(16)) + UiKit.Px(12);
            var mp = Event.current.mousePosition;
            var r = new Rect(Mathf.Min(mp.x + UiKit.Px(16), Screen.width - tw - 4), Mathf.Min(mp.y + UiKit.Px(18), Screen.height - th - 4), tw, th);
            UiKit.Rect(r, new Color(0.12f, 0.13f, 0.17f, 0.96f));
            UiKit.Rect(new Rect(r.x, r.y, r.width, UiKit.Px(2)), new Color(0.95f, 0.8f, 0.3f, 0.9f));
            GUI.Label(new Rect(r.x + UiKit.Px(8), r.y + UiKit.Px(6), r.width - UiKit.Px(16), r.height - UiKit.Px(8)), tip, style);
        }

        void DrawStatus(float y)
        {
            var net = NetworkManager.Instance;
            string status = null;
            if (net == null) status = "<color=#ff6b6b>NetworkManager가 없습니다 (Title 씬 구성 확인)</color>";
            else if (_loading) status = "전투 지역으로 이동 중...";
            else if (net.CurrentState == NetworkManager.State.Connecting) status = $"서버 연결 중... ({Time.unscaledTime - _connectStart:0.0}s)";
            else if (net.CurrentState == NetworkManager.State.Entering) status = "입장 중...";
            else if (!string.IsNullOrEmpty(GameSession.TitleMessage)) status = "<color=#ff8a80>" + GameSession.TitleMessage + "</color>";
            else if (!string.IsNullOrEmpty(_message) && Time.unscaledTime - _messageTime < 6f) status = "<color=#ffd27f>" + _message + "</color>";
            if (status != null)
                GUI.Label(new Rect(20, y, Screen.width - 40, UiKit.Px(60)), status, new GUIStyle(UiKit.Sized(UiKit.LabelCenter, 18)) { wordWrap = true });

            if (net != null && net.CurrentState == NetworkManager.State.Disconnected && !_loading)
            {
                float bw = UiKit.Px(220);
                if (GUI.Button(new Rect((Screen.width - bw) / 2, y + UiKit.Px(62), bw, UiKit.Px(44)), "다시 연결", UiKit.Sized(UiKit.Button, 18)))
                {
                    GameSession.TitleMessage = null;
                    Connect();
                }
            }
        }

        ////////////////////////////////////////////////////////////////
        // 메인: 조작법 + 이름 → 솔로 / 파티
        ////////////////////////////////////////////////////////////////
        static readonly string[,] Controls =
        {
            { "WASD", "이동 · 같은 키 두 번 = 구르기" }, { "마우스 / 좌클릭", "조준 / 사격 (유탄: 길게 누르면 곡사)" }, { "Space · Shift", "점프 · 누르는 동안 슬라이딩 (W 가속 · S 브레이크 · A/D 방향)" }, { "E", "시점 전환 (쿼터뷰 ↔ 숄더뷰 · 저격총 조준경)" },
            { "Q", "방금 들었던 총으로" }, { "1 2 · 3 · 4", "주무기 2칸 · 권총 · 투척(꾹 눌러 던지기)" }, { "7 · 8 · 9", "물고기 · 오징어 · 새우 (회복)" }, { "F", "줍기 · 비행기에서 뛰어내리기 · 살리기 · 가방 열기" }, { "Tab", "장비창·인벤토리 (끌어서 옮기기, 우클릭 장착)" },
            { "Z · C", "쿼터뷰 회전 (우클릭 끌기도 가능)" }, { "M", "전체 지도 (자기장·비행 경로)" }, { "← →", "사망 중 관전 대상 바꾸기" },
        };

        bool _compact;
        Screen_ _tipScreen;

        void DrawMain(float x, float y, float fw)
        {
            if (_compact)
            {
                // 짧은 화면: 조작법 한 줄 (터치면 트윈 스틱 설명)
                string tip = Application.isMobilePlatform
                    ? "<b>조작</b>  왼쪽 화면 끌기 이동(끝까지 = 슬라이딩) · 오른쪽 화면 끌기 조준·사격 · 오른쪽 버튼 구르기·F·무기·붕대·지도"
                    : "<b>조작</b>  WASD 이동(두 번 구르기) · Space 점프 · Shift 슬라이딩 · E 시점 · 좌클릭 사격 · 1·2 주무기 · 3 권총 · 4 투척 · 7·8·9 음식 · Tab 장비 · F 줍기 · M 지도";
                GUI.Label(new Rect(x - UiKit.Px(120), y, fw + UiKit.Px(240), UiKit.Px(48)), tip, new GUIStyle(UiKit.Sized(UiKit.LabelCenter, 15)) { wordWrap = true });
                y += UiKit.Px(56);
                DrawNameAndButtons(x, y, fw);
                return;
            }
            // 조작법 (19.6 타이틀 툴팁)
            float rowH = UiKit.Px(26);
            int n = Controls.GetLength(0);
            var box = new Rect(x, y, fw, rowH * n + UiKit.Px(48));
            UiKit.Panel(box, 0.35f);
            GUI.Label(new Rect(x + UiKit.Px(12), y + UiKit.Px(6), fw, UiKit.Px(26)), "<b>조작법</b>  <color=#999999>자기장 밖에 있으면 체력이 줄어듭니다</color>", UiKit.Sized(UiKit.Label, 17));
            var keyStyle = UiKit.Sized(UiKit.Label, 15);
            for (int i = 0; i < n; i++)
            {
                float ry = y + UiKit.Px(38) + i * rowH;
                GUI.Label(new Rect(x + UiKit.Px(16), ry, UiKit.Px(150), rowH), $"<color=#f2c94c>{Controls[i, 0]}</color>", keyStyle);
                GUI.Label(new Rect(x + UiKit.Px(170), ry, fw - UiKit.Px(180), rowH), Controls[i, 1], keyStyle);
            }
            y = box.yMax + UiKit.Px(18);
            DrawNameAndButtons(x, y, fw);
        }

        void DrawNameAndButtons(float x, float y, float fw)
        {
            float fh = UiKit.Px(48);
            GUI.Label(new Rect(x, y, fw, UiKit.Px(28)), "이름 (1~12자, 비우면 Guest####)", UiKit.Sized(UiKit.Label, 18));
            y += UiKit.Px(30);
            var fieldRect = new Rect(x, y, fw, fh);
            if (WebTextInput.Supported)
            {
                // WebGL: 클릭 시 HTML 입력창(한글 IME 지원)
                if (GUI.Button(fieldRect, string.IsNullOrEmpty(_name) ? "<color=#888888>클릭해서 이름 입력</color>" : _name,
                        new GUIStyle(UiKit.Field) { richText = true }) && !WebTextInput.IsOpen)
                    WebTextInput.Open("이름 (1~12자)", _name, NetConst.NameLength, v => { if (v != null) _name = v; });
            }
            else
            {
                _name = GUI.TextField(fieldRect, _name ?? "", NetConst.NameLength, UiKit.Field);
            }
            y += fh + UiKit.Px(16);

            float half = (fw - UiKit.Px(10)) / 2;
            bool ok = Connected;
            GUI.enabled = GUI.enabled && ok;
            // v14 (26.1): 생존전이 기본. 진영전·파티(진영전)는 아래 줄
            if (TipButton(new Rect(x, y, fw, UiKit.Px(60)), "생존전 시작", "100인 생존전(솔로). 대기실에서 기다리다 비행기에서 뛰어내립니다. 빈자리는 봇이 채웁니다.", UiKit.Button)) StartBr();
            y += UiKit.Px(70);
            if (TipButton(new Rect(x, y, half, UiKit.Px(50)), "진영전", "100 대 100 진영전(솔로). 다음 화면에서 진영을 고릅니다.", UiKit.Sized(UiKit.Button, 20))) GoSolo();
            if (TipButton(new Rect(x + half + UiKit.Px(10), y, half, UiKit.Px(50)), "진영전 파티", "최대 4명. 파티를 만들어 코드를 나눠 주거나, 받은 코드로 참가합니다. 빈 칸에는 봇을 넣을 수 있습니다.", UiKit.Sized(UiKit.Button, 20)))
                _screen = Screen_.PartyMenu;
            GUI.enabled = true;
            // 오프라인 연습장: 서버 연결 없이도 들어간다
            y += UiKit.Px(60);
            if (TipButton(new Rect(x, y, fw, UiKit.Px(44)), "연습장", "서버 없이 혼자 연습합니다. 과녁 10개에 피해·DPS가 표시되고, 진열대와 바닥 아이템으로 무기·악세서리를 바꿔 봅니다.", UiKit.Sized(UiKit.Button, 20))) StartPractice();
        }

        void StartPractice()
        {
            if (_loading) return;
            GameSession.TitleMessage = null;
            GameSession.StartPractice(CleanName());
            _loading = true;
            SceneManager.LoadSceneAsync(ArenaScene);
        }

        ////////////////////////////////////////////////////////////////
        // 진영 선택 (솔로 / 파티장)
        ////////////////////////////////////////////////////////////////
        void DrawTeamSelect(float x, float y, float fw, bool party)
        {
            GUI.Label(new Rect(x, y, fw, UiKit.Px(32)), party ? "<b>파티 진영 선택</b>" : "<b>진영 선택</b>", UiKit.Sized(UiKit.Label, 22));
            y += UiKit.Px(36);
            GUI.Label(new Rect(x, y, fw, UiKit.Px(24)), "<color=#999999>인원은 이 화면을 열 때 기준이며 시작할 때와 다를 수 있습니다</color>", UiKit.Sized(UiKit.Label, 14));
            y += UiKit.Px(32);
            float half = (fw - UiKit.Px(10)) / 2;
            for (byte t = 0; t < 2; t++)
            {
                var tr = new Rect(x + t * (half + UiKit.Px(10)), y, half, UiKit.Px(96));
                var c = GameSession.TeamColor(t);
                UiKit.Rect(tr, _team == t ? new Color(c.r, c.g, c.b, 0.85f) : new Color(c.r * 0.35f, c.g * 0.35f, c.b * 0.35f, 0.9f));
                int cnt = t == 0 ? _countL : _countR;
                string count = cnt < 0 ? "인원 확인 중..." : $"{cnt}명";
                if (GUI.Button(tr, $"{(_team == t ? "▶ " : "")}{GameSession.TeamName(t)}\n<size={UiKit.Px(16)}>{count}</size>", new GUIStyle(UiKit.Sized(UiKit.Button, 22)) { richText = true }))
                    _team = t;
            }
            y += UiKit.Px(110);
            if (party)
            {
                int humans = 0;
                foreach (var s in _slots) if (s.Kind == 1) humans++;
                GUI.Label(new Rect(x, y, fw, UiKit.Px(24)), $"<color=#bbbbbb>파티 사람 {humans}명이 같은 진영으로 들어갑니다 (봇은 자리가 있으면 이어서)</color>", UiKit.Sized(UiKit.Label, 14));
                y += UiKit.Px(30);
            }
            float bw = (fw - UiKit.Px(10)) / 2;
            if (GUI.Button(new Rect(x, y, bw, UiKit.Px(52)), "뒤로", UiKit.Sized(UiKit.Button, 20))) Back();
            bool canStart = Connected && (!party || (IsLeader && !_starting));
            GUI.enabled = GUI.enabled && canStart;
            if (GUI.Button(new Rect(x + bw + UiKit.Px(10), y, bw, UiKit.Px(52)), _starting ? "시작 중..." : "시작", UiKit.Button))
            {
                if (party) StartLobby(); else StartSolo();
            }
            GUI.enabled = true;
        }

        ////////////////////////////////////////////////////////////////
        // 파티 메뉴 (만들기 / 코드로 참가)
        ////////////////////////////////////////////////////////////////
        void DrawPartyMenu(float x, float y, float fw)
        {
            GUI.Label(new Rect(x, y, fw, UiKit.Px(32)), "<b>파티</b>  <color=#999999>최대 4명 · 같은 진영</color>", UiKit.Sized(UiKit.Label, 22));
            y += UiKit.Px(44);
            GUI.enabled = GUI.enabled && Connected;
            if (TipButton(new Rect(x, y, fw, UiKit.Px(56)), "파티 만들기", "초대 코드가 생깁니다. 친구에게 코드를 알려 주고, 빈 칸에는 [봇 추가]로 봇을 넣을 수 있습니다.", UiKit.Button)) CreateLobby();
            y += UiKit.Px(76);
            GUI.Label(new Rect(x, y, fw, UiKit.Px(28)), "코드로 참가", UiKit.Sized(UiKit.Label, 18));
            y += UiKit.Px(30);
            float half = (fw - UiKit.Px(10)) / 2;
            var codeRect = new Rect(x, y, half, UiKit.Px(50));
            if (WebTextInput.Supported)
            {
                if (GUI.Button(codeRect, string.IsNullOrEmpty(_code) ? "<color=#888888>파티 코드 입력</color>" : _code, new GUIStyle(UiKit.Field) { richText = true }) && !WebTextInput.IsOpen)
                    WebTextInput.Open("파티 코드 (6자)", _code, NetConst.PartyCodeLength, v => { if (v != null) _code = v.Trim().ToUpperInvariant(); });
            }
            else
            {
                _code = GUI.TextField(codeRect, _code ?? "", NetConst.PartyCodeLength, UiKit.Field).ToUpperInvariant();
            }
            if (TipButton(new Rect(x + half + UiKit.Px(10), y, half, UiKit.Px(50)), "참가", "파티장이 시작할 때까지 기다립니다. 진영은 파티장이 고릅니다.", UiKit.Sized(UiKit.Button, 20))) JoinLobby();
            GUI.enabled = true;
            y += UiKit.Px(72);
            if (GUI.Button(new Rect(x, y, fw, UiKit.Px(48)), "뒤로", UiKit.Sized(UiKit.Button, 20))) Back();
        }

        ////////////////////////////////////////////////////////////////
        // 로비: 4칸 + 코드 + 봇 추가 + 시작
        ////////////////////////////////////////////////////////////////
        void DrawLobby(float x, float y, float fw)
        {
            GUI.Label(new Rect(x, y, fw, UiKit.Px(32)), $"<b>파티 로비</b>  <color=#999999>{(IsLeader ? "파티장" : "파티원")}</color>", UiKit.Sized(UiKit.Label, 22));
            y += UiKit.Px(42);
            GUI.Label(new Rect(x, y, fw, UiKit.Px(40)), $"초대 코드  <b><size={UiKit.Px(30)}><color=#f2c94c>{_lobbyCode}</color></size></b>", UiKit.Sized(UiKit.Label, 18));
            if (TipButton(new Rect(x + fw - UiKit.Px(100), y, UiKit.Px(100), UiKit.Px(40)), "복사", "코드를 클립보드에 복사합니다.", UiKit.Sized(UiKit.Button, 18)))
            {
                PartyManager.CopyText(_lobbyCode);
                Notify($"코드 {_lobbyCode} 복사됨");
            }
            y += UiKit.Px(54);

            var nameStyle = UiKit.Sized(UiKit.Label, 19);
            var btn = UiKit.Sized(UiKit.Button, 16);
            float rowH = UiKit.Px(52);
            for (int i = 0; i < NetConst.LobbySlots; i++)
            {
                var r = new Rect(x, y, fw, rowH - UiKit.Px(6));
                UiKit.Panel(r, 0.4f);
                var s = _slots[i];
                float bw = UiKit.Px(110);
                var br = new Rect(r.xMax - bw - UiKit.Px(6), r.y + UiKit.Px(5), bw, r.height - UiKit.Px(10));
                switch (s.Kind)
                {
                    case 1:
                    {
                        string crown = i == _leaderSlot ? "<color=#f2c94c>★</color> " : "";
                        string me = i == _mySlot ? "  <color=#999999>(나)</color>" : "";
                        GUI.Label(new Rect(r.x + UiKit.Px(12), r.y, fw, r.height), $"{crown}{s.Name}{me}", new GUIStyle(nameStyle) { alignment = TextAnchor.MiddleLeft });
                        if (IsLeader && i != _mySlot && TipButton(br, "내보내기", "이 사람을 파티에서 내보냅니다.", btn))
                            SendTitle(new PacketWriter(PacketType.CS_LOBBY_KICK).WriteByte((byte)i));
                        break;
                    }
                    case 2:
                        GUI.Label(new Rect(r.x + UiKit.Px(12), r.y, fw, r.height), "<color=#9ad1ff>봇</color>  <color=#888888>시작하면 들어옵니다</color>", new GUIStyle(nameStyle) { alignment = TextAnchor.MiddleLeft });
                        if (IsLeader && GUI.Button(br, "빼기", btn))
                            SendTitle(new PacketWriter(PacketType.CS_LOBBY_BOT).WriteByte((byte)i).WriteByte(0));
                        break;
                    default:
                        GUI.Label(new Rect(r.x + UiKit.Px(12), r.y, fw, r.height), "<color=#666666>빈 칸</color>", new GUIStyle(nameStyle) { alignment = TextAnchor.MiddleLeft });
                        if (IsLeader && TipButton(br, "봇 추가", "이 칸에 봇을 넣습니다. 시작하면 봇이 파티원으로 들어와 파티장을 따라다닙니다.", btn))
                            SendTitle(new PacketWriter(PacketType.CS_LOBBY_BOT).WriteByte((byte)i).WriteByte(1));
                        break;
                }
                y += rowH;
            }
            y += UiKit.Px(10);
            float half = (fw - UiKit.Px(10)) / 2;
            if (GUI.Button(new Rect(x, y, half, UiKit.Px(52)), "나가기", UiKit.Sized(UiKit.Button, 20))) LeaveLobby();
            if (IsLeader)
            {
                if (TipButton(new Rect(x + half + UiKit.Px(10), y, half, UiKit.Px(52)), "시작", "진영을 고르면 파티 전원이 함께 들어갑니다.", UiKit.Button))
                {
                    _screen = Screen_.LobbyTeam;
                    RequestCounts();
                }
            }
            else
            {
                GUI.Label(new Rect(x + half + UiKit.Px(10), y, half, UiKit.Px(52)), "<color=#bbbbbb>파티장이 시작하기를 기다리는 중...</color>", UiKit.Sized(UiKit.LabelCenter, 16));
            }
        }
    }
}
