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

        void DrawMemberList()
        {
            if (!InParty) return;
            var net = NetworkManager.Instance;
            double now = net != null ? net.EstServerNow : 0;
            float w = UiKit.Px(230), row = UiKit.Px(40);
            float x = UiKit.Px(12), y = Screen.height * 0.36f;
            var head = UiKit.Sized(UiKit.Label, 14);
            UiKit.ShadowLabel(new Rect(x, y - UiKit.Px(22), w, UiKit.Px(20)), $"<b>파티</b> <color=#bbbbbb>{Code}</color>", head, GameSession.ColorParty);
            // [나가기] (한 번 더 눌러 확인)
            var lb = new Rect(x + w - UiKit.Px(84), y - UiKit.Px(26), UiKit.Px(84), UiKit.Px(22));
            AddUiRect(lb);
            if (GUI.Button(lb, _confirmLeave ? "정말 나가기" : "나가기", UiKit.Sized(UiKit.Button, 12)) || VirtualCursor.Clicked(lb))     // 잠금 중에는 가상 커서로
            {
                if (_confirmLeave) Leave(); else { _confirmLeave = true; _toastTime = -10f; }
            }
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
                if (m.State == StateDowned) where = "<color=#ffb74d>빈사 · 살려 주세요</color>";
                else if (m.State == StateDead && m.RespawnAtMs > 0)
                {
                    int sec = Mathf.Max(0, Mathf.CeilToInt((float)((m.RespawnAtMs - now) / 1000.0)));
                    where = $"<color=#ff8a80>사망 · 부활 {sec}초</color>";
                }
                GUI.Label(new Rect(r.x, r.y + UiKit.Px(2), w - UiKit.Px(8), UiKit.Px(18)), where, sub);
                var barColor = m.State == StateDowned ? new Color(1f, 0.6f, 0.2f) : new Color(0.45f, 0.9f, 0.35f);
                UiKit.Bar(new Rect(r.x + UiKit.Px(8), r.yMax - UiKit.Px(11), w - UiKit.Px(16), UiKit.Px(6)), m.InWorld ? m.Hp / 100f : 0f,
                    barColor, new Color(0, 0, 0, 0.6f));
                y += row;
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
