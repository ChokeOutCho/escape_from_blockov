using Blockov.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Blockov.Game
{
    /// <summary>
    /// Title 씬 (빌드 0): 이름 입력 → [시작] → 접속·입장 → TestArena 로드.
    /// 입장 실패/연결 실패/게임 중 끊김 사유를 표시한다.
    /// </summary>
    public sealed class TitleController : MonoBehaviour
    {
        public const string ArenaScene = "TestArena";
        const string PrefName = "blockov.name";
        const string PrefTeam = "blockov.team";

        string _name = "";
        byte _team;
        string _code = "";
        bool _loading;
        float _connectStart;

        void Start()
        {
            try { _name = PlayerPrefs.GetString(PrefName, ""); } catch { _name = ""; }
            if (string.IsNullOrEmpty(_name)) _name = GameSession.RequestedName ?? "";
            try { _team = (byte)Mathf.Clamp(PlayerPrefs.GetInt(PrefTeam, 0), 0, 1); } catch { _team = 0; }
            _code = GameSession.RequestedPartyMode == PartyMode.Join ? GameSession.RequestedPartyCode ?? "" : "";

            var net = NetworkManager.Instance;
            if (net != null)
            {
                // 게임에서 돌아온 경우 연결이 남아 있으면 정리 (구독 전에 해서 오류 메시지가 뜨지 않게)
                if (net.CurrentState != NetworkManager.State.Disconnected) net.Disconnect("return to title");
                net.HoldDispatch = false;
                net.EnterGameReceived += OnEnterGame;
                net.StateChanged += OnStateChanged;
            }
            Cursor.visible = true;
        }

        void OnDestroy()
        {
            var net = NetworkManager.Instance;
            if (net == null) return;
            net.EnterGameReceived -= OnEnterGame;
            net.StateChanged -= OnStateChanged;
        }

        void Update()
        {
            WebTextInput.Poll();
#if ENABLE_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null && kb.enterKey.wasPressedThisFrame && !WebTextInput.IsOpen) StartGame(PartyMode.Solo);
#endif
        }

        // v8: 혼자 / 파티 만들고 / 코드로 파티 참가 (game-spec 18.9). 참가는 파티의 진영으로 들어간다
        void StartGame(PartyMode mode)
        {
            var net = NetworkManager.Instance;
            if (net == null || _loading || net.CurrentState != NetworkManager.State.Disconnected) return;
            _name = (_name ?? "").Trim();
            if (_name.Length > NetConst.NameLength) _name = _name.Substring(0, NetConst.NameLength);
            _code = (_code ?? "").Trim().ToUpperInvariant();
            if (mode == PartyMode.Join && _code.Length != NetConst.PartyCodeLength)
            {
                GameSession.TitleMessage = "파티 코드 6자를 입력하세요.";
                return;
            }
            try { PlayerPrefs.SetString(PrefName, _name); PlayerPrefs.SetInt(PrefTeam, _team); PlayerPrefs.Save(); } catch { }
            GameSession.RequestedName = _name;
            GameSession.RequestedTeam = _team;
            GameSession.RequestedPartyMode = mode;
            GameSession.RequestedPartyCode = mode == PartyMode.Join ? _code : "";
            GameSession.TitleMessage = null;
            _connectStart = Time.unscaledTime;
            net.Connect(_name, _team, mode, GameSession.RequestedPartyCode);
        }

        void OnEnterGame(PacketReader r, EnterResult result)
        {
            if (result != EnterResult.Ok)
            {
                GameSession.TitleMessage = result switch
                {
                    EnterResult.ServerFull => "서버가 가득 찼습니다. 잠시 후 다시 시도해 주세요.",
                    EnterResult.VersionMismatch => "클라이언트 버전이 서버와 다릅니다. 페이지를 새로고침해 주세요.",
                    EnterResult.InvalidName => "사용할 수 없는 이름입니다.",
                    EnterResult.TeamLocked => $"{GameSession.TeamName(GameSession.RequestedTeam)} 진영이 가득 찼습니다. 잠시 후 다시 시도하거나 {GameSession.TeamName((byte)(1 - GameSession.RequestedTeam))} 진영으로 입장하세요.",
                    EnterResult.PartyNotFound => "파티 코드를 찾을 수 없습니다.",
                    EnterResult.PartyFull => "파티가 가득 찼습니다 (최대 4명).",
                    _ => "입장 실패: " + result,
                };
                return;
            }
            GameSession.ReadEnter(r);
            GameSession.EnterRealtime = Time.realtimeSinceStartup;
            _loading = true;
            SceneManager.LoadSceneAsync(ArenaScene);
        }

        void OnStateChanged(NetworkManager.State s)
        {
            if (s == NetworkManager.State.Disconnected && !_loading && GameSession.TitleMessage == null)
            {
                var net = NetworkManager.Instance;
                GameSession.TitleMessage = "서버에 연결할 수 없습니다." + (net != null && !string.IsNullOrEmpty(net.LastError) ? $"\n({net.LastError})" : "");
            }
        }

        void OnGUI()
        {
            UiKit.Begin();
            float w = Screen.width, h = Screen.height;
            UiKit.Rect(new Rect(0, 0, w, h), new Color(0.07f, 0.08f, 0.11f, 1f));

            float cx = w * 0.5f;
            float y = h * 0.22f;
            var titleStyle = new GUIStyle(UiKit.Title) { fontSize = Mathf.Min(UiKit.Title.fontSize, Mathf.RoundToInt(w / 14f)) };
            UiKit.ShadowLabel(new Rect(0, y, w, UiKit.Px(80)), "ESCAPE FROM BLOCKOV", titleStyle, new Color(0.95f, 0.8f, 0.3f));
            y += UiKit.Px(90);
            GUI.Label(new Rect(0, y, w, UiKit.Px(30)), "2.5D 100 대 100 진영전 · 깃발을 점령해 상대 본진까지 밀어내세요", UiKit.LabelCenter);
            y += UiKit.Px(60);

            var net = NetworkManager.Instance;
            bool busy = _loading || (net != null && net.CurrentState != NetworkManager.State.Disconnected);

            float fw = Mathf.Min(UiKit.Px(420), w - 40), fh = UiKit.Px(48);
            GUI.Label(new Rect(cx - fw / 2, y, fw, UiKit.Px(30)), "이름 (1~12자, 비우면 Guest####)", UiKit.Label);
            y += UiKit.Px(34);
            var fieldRect = new Rect(cx - fw / 2, y, fw, fh);
            GUI.enabled = !busy;
            if (WebTextInput.Supported)
            {
                // WebGL: 클릭 시 HTML 입력창(한글 IME 지원)
                if (GUI.Button(fieldRect, string.IsNullOrEmpty(_name) ? "<color=#888888>클릭해서 이름 입력</color>" : _name,
                        new GUIStyle(UiKit.Field) { richText = true }) && !WebTextInput.IsOpen)
                {
                    WebTextInput.Open("이름 (1~12자)", _name, NetConst.NameLength, v => { if (v != null) _name = v; });
                }
            }
            else
            {
                GUI.SetNextControlName("name");
                _name = GUI.TextField(fieldRect, _name ?? "", NetConst.NameLength, UiKit.Field);
            }
            y += fh + UiKit.Px(14);

            // 진영 선택 (18.10)
            GUI.Label(new Rect(cx - fw / 2, y, fw, UiKit.Px(28)), "진영", UiKit.Label);
            y += UiKit.Px(30);
            float half = (fw - UiKit.Px(10)) / 2;
            for (byte t = 0; t < 2; t++)
            {
                var tr = new Rect(cx - fw / 2 + t * (half + UiKit.Px(10)), y, half, UiKit.Px(46));
                var c = GameSession.TeamColor(t);
                UiKit.Rect(tr, _team == t ? new Color(c.r, c.g, c.b, 0.85f) : new Color(c.r * 0.35f, c.g * 0.35f, c.b * 0.35f, 0.9f));
                if (GUI.Button(tr, $"{(_team == t ? "▶ " : "")}{GameSession.TeamName(t)} ({(t == 0 ? "파랑" : "빨강")})", UiKit.Sized(UiKit.Button, 18))) _team = t;
            }
            y += UiKit.Px(58);

            if (GUI.Button(new Rect(cx - fw / 2, y, half, UiKit.Px(54)), busy ? "접속 중..." : "혼자 시작", UiKit.Button))
                StartGame(PartyMode.Solo);
            if (GUI.Button(new Rect(cx - fw / 2 + half + UiKit.Px(10), y, half, UiKit.Px(54)), busy ? "접속 중..." : "파티 만들고 시작", UiKit.Sized(UiKit.Button, 18)))
                StartGame(PartyMode.Create);
            y += UiKit.Px(66);

            // 파티 코드로 참가 (파티의 진영으로 들어간다)
            var codeRect = new Rect(cx - fw / 2, y, half, UiKit.Px(48));
            if (WebTextInput.Supported)
            {
                if (GUI.Button(codeRect, string.IsNullOrEmpty(_code) ? "<color=#888888>파티 코드 입력</color>" : _code, new GUIStyle(UiKit.Field) { richText = true }) && !WebTextInput.IsOpen)
                    WebTextInput.Open("파티 코드 (6자)", _code, NetConst.PartyCodeLength, v => { if (v != null) _code = v.Trim().ToUpperInvariant(); });
            }
            else
            {
                _code = GUI.TextField(codeRect, _code ?? "", NetConst.PartyCodeLength, UiKit.Field).ToUpperInvariant();
            }
            if (GUI.Button(new Rect(cx - fw / 2 + half + UiKit.Px(10), y, half, UiKit.Px(48)), "파티 참가", UiKit.Sized(UiKit.Button, 18)))
                StartGame(PartyMode.Join);
            GUI.enabled = true;
            y += UiKit.Px(66);

            string status = null;
            if (net == null) status = "<color=#ff6b6b>NetworkManager가 없습니다 (Title 씬 구성 확인)</color>";
            else if (_loading) status = "전투 지역으로 이동 중...";
            else if (net.CurrentState == NetworkManager.State.Connecting) status = $"서버 연결 중... ({Time.unscaledTime - _connectStart:0.0}s)";
            else if (net.CurrentState == NetworkManager.State.Entering) status = "입장 중...";
            else if (!string.IsNullOrEmpty(GameSession.TitleMessage)) status = "<color=#ff8a80>" + GameSession.TitleMessage + "</color>";
            if (status != null)
                GUI.Label(new Rect(0, y, w, UiKit.Px(60)), status, new GUIStyle(UiKit.LabelCenter) { wordWrap = true });

            var small = UiKit.Sized(UiKit.Label, 14);
            small.normal.textColor = new Color(1, 1, 1, 0.4f);
            GUI.Label(new Rect(UiKit.Px(10), h - UiKit.Px(28), w, UiKit.Px(24)),
                $"server: {(net != null ? net.ServerUrl : "-")}   protocol v{NetConst.ProtocolVersion}", small);
        }
    }
}
