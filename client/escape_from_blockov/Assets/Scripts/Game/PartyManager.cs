using System.Collections.Generic;
using Blockov.Net;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Blockov.Game
{
    /// <summary>
    /// v8 파티 (game-spec 18.9): 코드 6자, 최대 4명, 같은 진영.
    ///  - SC_PARTY_INFO(구성·파티장·코드), SC_PARTY_POS(1초마다 위치·HP·부활 시각, 3x3 밖이어도), SC_PARTY_INVITE, SC_PARTY_RESULT
    ///  - P: 파티 패널(만들기·코드 복사·나가기·추방), 아군 캐릭터 우클릭: [파티 초대], 초대 받으면 10초 수락/거절 창
    ///  - HUD(GameHUD.OnGUI가 OnHudGUI 호출): 왼쪽 파티원 목록, 초대 창, 우클릭 메뉴, 결과 알림
    /// </summary>
    public sealed class PartyManager : MonoBehaviour
    {
        public sealed class Member
        {
            public uint Id;
            public string Name;
            public ushort Hp;
            public bool Alive;
            public Vector2 Pos;
            public bool HasPos;
            public double RespawnAtMs;
        }

        public string Code { get; private set; } = "";
        public uint LeaderId { get; private set; }
        public readonly List<Member> Members = new List<Member>();
        public bool InParty => Members.Count > 0;
        public bool IsLeader => InParty && LeaderId == GameSession.MyPlayerId;
        public bool PanelOpen { get; set; }

        uint _inviterId;
        string _inviterName;
        float _inviteUntil = -1f;
        string _toast;
        float _toastTime = -10f;
        uint _menuTarget;
        Vector2 _menuPos;
        bool _menuOpen;

        GameController _gc;

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] static extern void BlockovClipboard_Copy(string text);
#endif

        void Awake() => _gc = GetComponent<GameController>();

        public bool IsMember(uint id)
        {
            foreach (var m in Members) if (m.Id == id) return true;
            return false;
        }

        public Member Find(uint id)
        {
            foreach (var m in Members) if (m.Id == id) return m;
            return null;
        }

        void Toast(string text) { _toast = text; _toastTime = Time.time; }

        ////////////////////////////////////////////////////////////////
        // 패킷
        ////////////////////////////////////////////////////////////////
        public void OnInfo(PacketReader r)
        {
            var code = new char[NetConst.PartyCodeLength];
            int len = 0;
            for (int i = 0; i < code.Length; i++) { byte b = r.ReadByte(); if (b != 0) code[len++] = (char)b; }
            LeaderId = r.ReadUInt32();
            int n = r.ReadByte();
            var old = new Dictionary<uint, Member>();
            foreach (var m in Members) old[m.Id] = m;
            bool wasIn = InParty;
            Members.Clear();
            for (int i = 0; i < n; i++)
            {
                uint id = r.ReadUInt32();
                string name = r.ReadName();
                ushort hp = r.ReadUInt16();
                bool alive = r.ReadByte() != 0;
                if (!old.TryGetValue(id, out var m)) m = new Member { Id = id };
                m.Name = name; m.Hp = hp; m.Alive = alive;
                if (alive) m.RespawnAtMs = 0;
                Members.Add(m);
            }
            Code = n > 0 ? new string(code, 0, len) : "";
            if (!wasIn && InParty) Toast($"파티 {Code}");
            if (wasIn && !InParty) Toast("파티를 떠났습니다");
        }

        public void OnPos(PacketReader r)
        {
            int n = r.ReadByte();
            for (int i = 0; i < n; i++)
            {
                uint id = r.ReadUInt32();
                float x = r.ReadFloat(), z = r.ReadFloat();
                ushort hp = r.ReadUInt16();
                uint respawnAt = r.ReadUInt32();
                var m = Find(id);
                if (m == null) continue;
                m.Pos = new Vector2(x, z);
                m.HasPos = true;
                m.Hp = hp;
                m.Alive = respawnAt == 0;
                m.RespawnAtMs = respawnAt;
            }
        }

        public void OnInvite(PacketReader r)
        {
            _inviterId = r.ReadUInt32();
            _inviterName = r.ReadName();
            _inviteUntil = Time.time + 10f;
        }

        public void OnResult(PacketReader r)
        {
            var code = (PartyResult)r.ReadByte();
            switch (code)
            {
                case PartyResult.Ok: break;
                case PartyResult.NoTarget: Toast("초대할 수 없는 대상입니다 (같은 진영, 가까운 곳)"); break;
                case PartyResult.TargetHasParty: Toast("이미 파티가 있습니다"); break;
                case PartyResult.Full: Toast("파티가 가득 찼습니다 (최대 4명)"); break;
                case PartyResult.NoPermission: Toast("파티장만 할 수 있습니다"); break;
                case PartyResult.Declined: Toast("초대를 거절했습니다"); break;
                case PartyResult.Timeout: Toast("초대가 만료되었습니다"); break;
                case PartyResult.Kicked: Toast("파티에서 추방되었습니다"); break;
            }
        }

        ////////////////////////////////////////////////////////////////
        // 동작
        ////////////////////////////////////////////////////////////////
        static void Send(PacketWriter w) { if (NetworkManager.Instance != null) NetworkManager.Instance.Send(w); }
        public void Create() => Send(new PacketWriter(PacketType.CS_PARTY_CREATE));
        public void Leave() => Send(new PacketWriter(PacketType.CS_PARTY_LEAVE));
        public void Kick(uint id) => Send(new PacketWriter(PacketType.CS_PARTY_KICK).WriteUInt32(id));
        public void Invite(uint id) { Send(new PacketWriter(PacketType.CS_PARTY_INVITE).WriteUInt32(id)); Toast("초대를 보냈습니다"); }
        void Reply(bool accept)
        {
            Send(new PacketWriter(PacketType.CS_PARTY_INVITE_REPLY).WriteUInt32(_inviterId).WriteByte((byte)(accept ? 1 : 0)));
            _inviteUntil = -1f;
        }

        public void CopyCode()
        {
            if (string.IsNullOrEmpty(Code)) return;
#if UNITY_WEBGL && !UNITY_EDITOR
            BlockovClipboard_Copy(Code);
#else
            GUIUtility.systemCopyBuffer = Code;
#endif
            Toast($"코드 {Code} 복사됨");
        }

        void Update()
        {
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.pKey.wasPressedThisFrame) PanelOpen = !PanelOpen;
                if (kb.escapeKey.wasPressedThisFrame) { PanelOpen = false; _menuOpen = false; }
            }
            // 아군 캐릭터 우클릭 → 메뉴 (game-spec 18.9)
            var mouse = Mouse.current;
            if (mouse != null && mouse.rightButton.wasPressedThisFrame && _gc != null && _gc.Rig != null)
            {
                var cam = _gc.Rig.GetComponent<Camera>();
                var mp = mouse.position.ReadValue();
                _menuOpen = false;
                float best = UiKit.Px(40);
                foreach (var rc in _gc.RemoteCharacters)
                {
                    if (rc == null || rc.IsDying || rc.Team != GameSession.MyTeam) continue;
                    var sp = cam.WorldToScreenPoint(rc.transform.position + Vector3.up);
                    if (sp.z < 0) continue;
                    float d = (new Vector2(sp.x, sp.y) - mp).magnitude;
                    if (d <= best) { best = d; _menuTarget = rc.PlayerId; _menuOpen = true; _menuPos = new Vector2(mp.x, Screen.height - mp.y); }
                }
            }
#endif
            if (_inviteUntil > 0 && Time.time > _inviteUntil) _inviteUntil = -1f;
        }

        /// <summary>마우스가 파티 UI(패널·메뉴·초대 창) 위인가 → 사격 안 함</summary>
        public static bool IsPointerOverUi(Vector2 screenPos)
        {
            var gui = new Vector2(screenPos.x, Screen.height - screenPos.y);
            foreach (var r in s_uiRects) if (r.Contains(gui)) return true;
            return false;
        }
        static readonly List<Rect> s_uiRects = new List<Rect>();

        ////////////////////////////////////////////////////////////////
        // HUD (GameHUD.OnGUI에서 호출)
        ////////////////////////////////////////////////////////////////
        public void OnHudGUI()
        {
            if (Event.current.type == EventType.Layout) s_uiRects.Clear();
            DrawMemberList();
            DrawInvite();
            DrawMenu();
            if (PanelOpen) DrawPanel();
            DrawToast();
        }

        void AddUiRect(Rect r) { if (Event.current.type == EventType.Layout || Event.current.type == EventType.Repaint) if (!s_uiRects.Contains(r)) s_uiRects.Add(r); }

        void DrawMemberList()
        {
            if (!InParty) return;
            var net = NetworkManager.Instance;
            double now = net != null ? net.EstServerNow : 0;
            float w = UiKit.Px(230), row = UiKit.Px(40);
            float x = UiKit.Px(12), y = Screen.height * 0.36f;
            var head = UiKit.Sized(UiKit.Label, 14);
            UiKit.ShadowLabel(new Rect(x, y - UiKit.Px(22), w, UiKit.Px(20)), $"<b>파티</b> <color=#bbbbbb>{Code}</color>", head, GameSession.ColorParty);
            var name = UiKit.Sized(UiKit.Label, 15);
            var sub = UiKit.Sized(UiKit.LabelRight, 12);
            foreach (var m in Members)
            {
                var r = new Rect(x, y, w, row - UiKit.Px(4));
                UiKit.Panel(r, 0.45f);
                bool me = m.Id == GameSession.MyPlayerId;
                string crown = m.Id == LeaderId ? "★ " : "";
                GUI.Label(new Rect(r.x + UiKit.Px(8), r.y + UiKit.Px(2), w, UiKit.Px(20)), $"{crown}{(me ? "<color=#ffffff>" : "<color=#b9f28c>")}{m.Name}</color>", name);
                string where = me ? "" : (m.HasPos ? $"{GameSession.RegionLabelAt(m.Pos)}" : "");
                if (!m.Alive && m.RespawnAtMs > 0)
                {
                    int sec = Mathf.Max(0, Mathf.CeilToInt((float)((m.RespawnAtMs - now) / 1000.0)));
                    where = $"<color=#ff8a80>사망 · 부활 {sec}초</color>";
                }
                GUI.Label(new Rect(r.x, r.y + UiKit.Px(2), w - UiKit.Px(8), UiKit.Px(18)), where, sub);
                UiKit.Bar(new Rect(r.x + UiKit.Px(8), r.yMax - UiKit.Px(11), w - UiKit.Px(16), UiKit.Px(6)), m.Alive ? m.Hp / 100f : 0f,
                    new Color(0.45f, 0.9f, 0.35f), new Color(0, 0, 0, 0.6f));
                y += row;
            }
        }

        void DrawInvite()
        {
            if (_inviteUntil < 0) return;
            float w = UiKit.Px(420), h = UiKit.Px(110);
            var r = new Rect((Screen.width - w) / 2, UiKit.Px(150), w, h);
            AddUiRect(r);
            UiKit.Panel(r, 0.85f);
            int sec = Mathf.Max(0, Mathf.CeilToInt(_inviteUntil - Time.time));
            GUI.Label(new Rect(r.x, r.y + UiKit.Px(10), w, UiKit.Px(28)), $"<b>{_inviterName}</b> 님의 파티 초대  <color=#aaaaaa>{sec}초</color>", UiKit.Sized(UiKit.LabelCenter, 18));
            float bw = UiKit.Px(150), bh = UiKit.Px(42);
            if (GUI.Button(new Rect(r.center.x - bw - UiKit.Px(8), r.yMax - bh - UiKit.Px(12), bw, bh), "수락", UiKit.Sized(UiKit.Button, 17))) Reply(true);
            if (GUI.Button(new Rect(r.center.x + UiKit.Px(8), r.yMax - bh - UiKit.Px(12), bw, bh), "거절", UiKit.Sized(UiKit.Button, 17))) Reply(false);
        }

        void DrawMenu()
        {
            if (!_menuOpen) return;
            var target = _gc != null && _gc.Remotes.TryGetValue(_menuTarget, out var rc) ? rc : null;
            if (target == null) { _menuOpen = false; return; }
            float w = UiKit.Px(170), h = UiKit.Px(76);
            var r = new Rect(Mathf.Min(_menuPos.x, Screen.width - w), Mathf.Min(_menuPos.y, Screen.height - h), w, h);
            AddUiRect(r);
            UiKit.Panel(r, 0.85f);
            GUI.Label(new Rect(r.x + UiKit.Px(8), r.y + UiKit.Px(4), w, UiKit.Px(22)), target.DisplayName, UiKit.Sized(UiKit.Label, 14));
            bool can = !IsMember(_menuTarget) && (!InParty || Members.Count < 4);
            GUI.enabled = can;
            if (GUI.Button(new Rect(r.x + UiKit.Px(6), r.y + UiKit.Px(30), w - UiKit.Px(12), UiKit.Px(38)), IsMember(_menuTarget) ? "파티원" : "파티 초대", UiKit.Sized(UiKit.Button, 15)))
            {
                Invite(_menuTarget);
                _menuOpen = false;
            }
            GUI.enabled = true;
        }

        void DrawPanel()
        {
            float w = UiKit.Px(400), h = UiKit.Px(InParty ? 140 + 44 * Members.Count : 150);
            var r = new Rect((Screen.width - w) / 2, (Screen.height - h) / 2, w, h);
            AddUiRect(r);
            UiKit.Panel(r, 0.88f);
            GUI.Label(new Rect(r.x + UiKit.Px(14), r.y + UiKit.Px(8), w, UiKit.Px(30)), "<b>파티</b>  <color=#aaaaaa>(P/Esc 닫기 · 최대 4명 · 아군 우클릭으로 초대)</color>", UiKit.Sized(UiKit.Label, 17));
            if (GUI.Button(new Rect(r.xMax - UiKit.Px(40), r.y + UiKit.Px(8), UiKit.Px(30), UiKit.Px(28)), "X", UiKit.Sized(UiKit.Button, 16))) PanelOpen = false;
            float y = r.y + UiKit.Px(48);
            var btn = UiKit.Sized(UiKit.Button, 16);
            if (!InParty)
            {
                GUI.Label(new Rect(r.x + UiKit.Px(14), y, w, UiKit.Px(26)), "파티가 없습니다. 만들면 코드가 생깁니다.", UiKit.Sized(UiKit.Label, 15));
                if (GUI.Button(new Rect(r.x + UiKit.Px(14), y + UiKit.Px(36), w - UiKit.Px(28), UiKit.Px(44)), "파티 만들기", btn)) Create();
                return;
            }
            GUI.Label(new Rect(r.x + UiKit.Px(14), y, w, UiKit.Px(34)), $"코드  <b><size={UiKit.Px(24)}>{Code}</size></b>", UiKit.Sized(UiKit.Label, 16));
            if (GUI.Button(new Rect(r.xMax - UiKit.Px(110), y, UiKit.Px(96), UiKit.Px(34)), "복사", btn)) CopyCode();
            y += UiKit.Px(46);
            foreach (var m in Members)
            {
                bool me = m.Id == GameSession.MyPlayerId;
                GUI.Label(new Rect(r.x + UiKit.Px(14), y, w, UiKit.Px(34)), $"{(m.Id == LeaderId ? "★ " : "")}{m.Name}{(me ? "  <color=#aaaaaa>(나)</color>" : "")}", UiKit.Sized(UiKit.Label, 16));
                if (IsLeader && !me && GUI.Button(new Rect(r.xMax - UiKit.Px(110), y, UiKit.Px(96), UiKit.Px(34)), "추방", btn)) Kick(m.Id);
                y += UiKit.Px(44);
            }
            if (GUI.Button(new Rect(r.x + UiKit.Px(14), r.yMax - UiKit.Px(52), w - UiKit.Px(28), UiKit.Px(40)), "파티 나가기", btn)) Leave();
        }

        void DrawToast()
        {
            if (string.IsNullOrEmpty(_toast)) return;
            float age = Time.time - _toastTime;
            if (age > 3f) return;
            float a = Mathf.Clamp01((3f - age) / 0.5f);
            UiKit.ShadowLabel(new Rect(0, Screen.height * 0.62f, Screen.width, UiKit.Px(26)), _toast, UiKit.Sized(UiKit.LabelCenter, 17),
                new Color(0.75f, 1f, 0.6f, a));
        }
    }
}
