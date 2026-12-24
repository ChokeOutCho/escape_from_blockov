using System.Collections.Generic;
using Blockov.Net;
using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Blockov.Game
{
    /// <summary>
    /// 게임 안 파티 (game-spec 18.9, v9 19.12): 파티는 타이틀 로비에서만 만든다. 게임 안에서는 목록·위치·관전·나가기만.
    ///  - SC_PARTY_INFO(구성·파티장·코드·상태), SC_PARTY_POS(위치·HP·부활 시각·상태, 3x3 밖이어도)
    ///  - HUD(GameHUD.OnGUI가 OnHudGUI 호출): 왼쪽 파티원 목록 + [나가기]
    /// </summary>
    public sealed class PartyManager : MonoBehaviour
    {
        public const byte StateAlive = 0, StateDowned = 1, StateDead = 2;

        public sealed class Member
        {
            public uint Id;
            public string Name;
            public ushort Hp;
            public byte State;          // 0 생존 1 빈사 2 사망
            public bool Alive => State == StateAlive;
            public bool InWorld => State != StateDead;
            public Vector2 Pos;
            public bool HasPos;
            public double RespawnAtMs;
        }

        public string Code { get; private set; } = "";
        public uint LeaderId { get; private set; }
        public readonly List<Member> Members = new List<Member>();
        public bool InParty => Members.Count > 0;
        public bool IsLeader => InParty && LeaderId == GameSession.MyPlayerId;

        string _toast;
        float _toastTime = -10f;
        bool _confirmLeave;

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] static extern void BlockovClipboard_Copy(string text);
#endif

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

        /// <summary>살아 있는(빈사 아님) 다른 파티원이 있는가 → 사망 시 파티원 관전, 없으면 무작위 교전 관전 (19.4)</summary>
        public bool HasAliveOther
        {
            get
            {
                foreach (var m in Members) if (m.Id != GameSession.MyPlayerId && m.Alive) return true;
                return false;
            }
        }

        void Toast(string text) { _toast = text; _toastTime = Time.time; }

        public static void CopyText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
#if UNITY_WEBGL && !UNITY_EDITOR
            BlockovClipboard_Copy(text);
#else
            GUIUtility.systemCopyBuffer = text;
#endif
        }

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
                byte alive = r.ReadByte();      // v9: 0 사망 1 생존 2 빈사
                if (!old.TryGetValue(id, out var m)) m = new Member { Id = id };
                m.Name = name; m.Hp = hp;
                m.State = alive == 1 ? StateAlive : alive == 2 ? StateDowned : StateDead;
                if (m.State != StateDead && alive == 1) m.RespawnAtMs = 0;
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
                byte st = r.ReadByte();
                var m = Find(id);
                if (m == null) continue;
                m.Pos = new Vector2(x, z);
                m.HasPos = true;
                m.Hp = hp;
                m.State = st <= StateDead ? st : StateAlive;
                m.RespawnAtMs = respawnAt;
            }
        }

        public void OnResult(PacketReader r)
        {
            var code = (PartyResult)r.ReadByte();
            if (code == PartyResult.Kicked) Toast("파티에서 나갔습니다");
        }

        public void Leave()
        {
            if (NetworkManager.Instance != null) NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_PARTY_LEAVE));
            _confirmLeave = false;
        }

        /// <summary>마우스가 파티 UI([나가기]) 위인가 → 사격 안 함</summary>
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
            DrawToast();
        }

        void AddUiRect(Rect r) { if (Event.current.type == EventType.Layout || Event.current.type == EventType.Repaint) if (!s_uiRects.Contains(r)) s_uiRects.Add(r); }

        static readonly Color[] s_portrait =
        {
            new Color(0.55f, 0.85f, 0.95f), new Color(0.98f, 0.72f, 0.55f), new Color(0.78f, 0.7f, 0.95f),
            new Color(0.98f, 0.86f, 0.45f), new Color(0.6f, 0.9f, 0.65f), new Color(0.98f, 0.62f, 0.7f),
        };

        /// <summary>2026-12-12 카툰 HUD: 좌하단 파티 카드 (나 먼저). 동그란 얼굴 자리(이름 첫 글자) + 이름 + 상태 + 민트 HP 바</summary>
        void DrawMemberList()
        {
            if (!InParty) return;
            var net = NetworkManager.Instance;
            double now = net != null ? net.EstServerNow : 0;
            float w = UiKit.Px(280), row = UiKit.Px(60), gap = UiKit.Px(8);
            float x = UiKit.Px(14);
            int n = Members.Count;
            float y = Screen.height - UiKit.Px(28) - n * row - (n - 1) * gap;

            // 머리줄: 파티 코드 + [나가기] (한 번 더 눌러 확인)
            var head = UiKit.Sized(UiKit.Label, 14);
            UiKit.OutlineLabel(new Rect(x + UiKit.Px(4), y - UiKit.Px(28), w, UiKit.Px(22)), $"파티 {Code}", head, GameSession.ColorParty);
            var lb = new Rect(x + w - UiKit.Px(88), y - UiKit.Px(32), UiKit.Px(88), UiKit.Px(24));
            AddUiRect(lb);
            UiKit.Card(lb, lb.height * 0.5f, _confirmLeave ? new Color(1f, 0.8f, 0.75f) : UiKit.Cream, null, 2f);
            GUI.Label(lb, _confirmLeave ? "정말 나가기" : "나가기", UiKit.InkStyle(12));
            if (GUI.Button(lb, GUIContent.none, GUIStyle.none) || VirtualCursor.Clicked(lb))     // 잠금 중에는 가상 커서로
            {
                if (_confirmLeave) Leave(); else { _confirmLeave = true; _toastTime = -10f; }
            }

            var order = new List<Member>(Members);
            order.Sort((a, b) => (b.Id == GameSession.MyPlayerId).CompareTo(a.Id == GameSession.MyPlayerId));
            foreach (var m in order)
            {
                var r = new Rect(x, y, w, row);
                bool me = m.Id == GameSession.MyPlayerId;
                bool dead = m.State == StateDead;
                UiKit.Card(r, row * 0.5f, dead ? UiKit.CreamDim : UiKit.Cream);

                // 얼굴 자리: 색 원 + 이름 첫 글자
                float pr = row * 0.5f - UiKit.Px(6);
                var pc = new Vector2(r.x + UiKit.Px(6) + pr, r.center.y);
                UiKit.Circle(pc, pr, UiKit.Ink);
                var face = s_portrait[(int)(m.Id % (uint)s_portrait.Length)];
                if (dead) face = Color.Lerp(face, Color.gray, 0.7f);
                UiKit.Circle(pc, pr - Mathf.Max(2f, UiKit.Px(2.5f)), face);
                string initial = string.IsNullOrEmpty(m.Name) ? "?" : m.Name.Substring(0, 1);
                GUI.Label(new Rect(pc.x - pr, pc.y - pr, pr * 2, pr * 2), initial, UiKit.InkStyle(20));
                if (m.Id == LeaderId)
                {
                    var cc = new Vector2(pc.x + pr * 0.75f, pc.y - pr * 0.75f);
                    UiKit.Circle(cc, UiKit.Px(8), UiKit.Ink);
                    UiKit.Circle(cc, UiKit.Px(6.5f), UiKit.Gold);
                }

                float tx = pc.x + pr + UiKit.Px(10);
                GUI.Label(new Rect(tx, r.y + UiKit.Px(6), w, UiKit.Px(24)), me ? "나" : m.Name, UiKit.InkStyle(18, TextAnchor.MiddleLeft));
                string where = me ? "" : (m.HasPos ? GameSession.RegionLabelAt(m.Pos) : "");
                if (m.State == StateDowned) where = "<color=#d9822b>빈사 · 살려 주세요</color>";
                else if (dead && m.RespawnAtMs > 0)
                {
                    int sec = Mathf.Max(0, Mathf.CeilToInt((float)((m.RespawnAtMs - now) / 1000.0)));
                    where = $"<color=#d9534f>사망 · 부활 {sec}초</color>";
                }
                else if (dead) where = "<color=#d9534f>사망</color>";
                if (where.Length > 0)
                    GUI.Label(new Rect(r.x, r.y + UiKit.Px(8), w - UiKit.Px(18), UiKit.Px(20)), where, UiKit.InkStyle(12, TextAnchor.MiddleRight, false));
                var barColor = m.State == StateDowned ? new Color(1f, 0.6f, 0.2f) : UiKit.Mint;
                UiKit.PillBar(new Rect(tx, r.yMax - UiKit.Px(22), r.xMax - tx - UiKit.Px(18), UiKit.Px(12)), m.InWorld ? m.Hp / Mathf.Max(1f, GameSession.MaxHp) : 0f, barColor, UiKit.Track);
                y += row + gap;
            }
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
