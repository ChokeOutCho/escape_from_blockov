using Blockov.Net;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v16 장비창·인벤토리·가방 창 (game-spec 29.2). GameHUD.OnGUI에서 그린다 (IMGUI).
    ///  - Tab: 장비창 + 인벤토리. 가방·에어드랍을 열면(F) 오른쪽에 가방 칸이 함께 열린다
    ///  - 끌어다 놓기 = CS_ITEM_MOVE(From, To), 오른쪽 클릭·두 번 클릭 = 알아서(장착·줍기·넣기), 가방 칸 빈 곳에 놓기 = 가방에 넣기
    ///  - 결과는 서버 SC_INVENTORY·SC_CONTAINER_CONTENTS로만 바뀐다 (예측 없음)
    ///  - v17 (33장): 주무기 2칸·보조장비 2칸·악세서리 칸(총 2, 방탄복·가방 1). 창 밖에 놓기 = 바닥에 버리기, 마우스를 올리면 설명
    /// </summary>
    public static class InventoryUI
    {
        const byte NoLoc = 0xFD;
        static byte s_drag = NoLoc;
        static GameSession.ItemStack s_dragStack;
        static Vector2 s_dragFrom;
        static Rect s_contRect;
        static bool s_contOpen;

        // 보이는 순서: 주무기 1·2, 권총, 투척, 방탄복, 가방, 보조장비 1·2
        static readonly int[] Order = { NetConst.EquipW1, NetConst.EquipMain2, NetConst.EquipW2, NetConst.EquipThrow, NetConst.EquipVest, NetConst.EquipBag, NetConst.EquipGear1, NetConst.EquipGear2 };
        static readonly string[] OrderLabel = { "1  주무기", "2  주무기", "3  권총", "4  투척", "방탄복", "가방", "보조장비", "보조장비" };
        static int AccCount(int e) => e == NetConst.EquipW1 || e == NetConst.EquipW2 || e == NetConst.EquipMain2 ? 2 : e == NetConst.EquipVest || e == NetConst.EquipBag ? 1 : 0;
        static byte s_hover;

        /// <summary>창을 그린다. 보이면 true (window = 마우스 판정용 전체 영역)</summary>
        public static bool Draw(GameController gc, out Rect window)
        {
            window = default;
            var cm = gc.Containers;
            bool cont = cm != null && cm.OpenContainer != null && cm.OpenContents != null;
            if (!gc.ShowInventory && !cont) { s_drag = NoLoc; return false; }

            float slot = UiKit.Px(64), es = UiKit.Px(54), gap = UiKit.Px(8), pad = UiKit.Px(16), head = UiKit.Px(44);
            int cols = 4;
            float equipW = UiKit.Px(330);
            float invW = cols * slot + (cols - 1) * gap + pad * 2;
            int cap = Mathf.Clamp(GameSession.Capacity, 0, NetConst.MaxInvSlots);
            int invRows = Mathf.Max(2, (cap + cols - 1) / cols);
            float equipH = head + NetConst.EquipCount * (es + gap) + pad;
            float invH = head + invRows * (slot + gap) + pad + UiKit.Px(30);
            int contN = cont ? cm.OpenContents.Items.Count : 0;
            int contRows = Mathf.Max(2, (contN + 1 + cols - 1) / cols);
            float contH = head + contRows * (slot + gap) + pad + UiKit.Px(54);
            float h = Mathf.Max(equipH, Mathf.Max(invH, cont ? contH : 0f));
            float w = equipW + invW + (cont ? invW + gap : 0f) + gap;
            var r = new Rect((Screen.width - w) * 0.5f, Mathf.Max(UiKit.Px(70), (Screen.height - h) * 0.5f - UiKit.Px(40)), w, h);
            window = r;
            s_hover = 0;

            var e = Event.current;
            Vector2 mouse = e.mousePosition;
            bool practice = GameSession.Practice;

            // 장비
            var er = new Rect(r.x, r.y, equipW, h);
            UiKit.Card(er, UiKit.Px(18));
            GUI.Label(new Rect(er.x + pad, er.y + UiKit.Px(8), er.width, UiKit.Px(30)), "장비", UiKit.InkStyle(20, TextAnchor.MiddleLeft));
            for (int o = 0; o < Order.Length; o++)
            {
                int i = Order[o];
                var sr = new Rect(er.x + pad, er.y + head + o * (es + gap), es, es);
                var st = GameSession.Equip[i];
                if (i == NetConst.EquipW2 && st.Empty) st = new GameSession.ItemStack { Id = GameSession.PistolWeaponId, Count = 1 };
                Slot(sr, (byte)(NetConst.LocEquip + i), st, !practice, mouse, cm);
                var lr = new Rect(sr.xMax + gap, sr.y, er.xMax - sr.xMax - gap - pad, UiKit.Px(20));
                string sub = OrderLabel[o];
                var d = st.Empty ? null : GameSession.Item(st.Id);
                if (i == NetConst.EquipVest && d != null) sub += $"  <size={UiKit.Px(12)}>-{d.V1}% · {st.Dur}/{d.V2}</size>";
                if (i == NetConst.EquipBag && d != null) sub += $"  <size={UiKit.Px(12)}>+{d.V1}칸</size>";
                var ls = UiKit.InkStyle(14, TextAnchor.MiddleLeft); ls.richText = true;
                GUI.Label(lr, sub, ls);
                float a = UiKit.Px(28);
                for (int k = 0; k < AccCount(i); k++)
                {
                    var ar = new Rect(lr.x + k * (a + UiKit.Px(6)), lr.yMax + UiKit.Px(4), a, a);
                    byte acc = st.Acc != null && k < st.Acc.Length ? st.Acc[k] : (byte)0;
                    Slot(ar, (byte)(NetConst.LocAcc + i * NetConst.AccSlots + k), acc != 0 ? new GameSession.ItemStack { Id = acc, Count = 1 } : default, !practice && !st.Empty, mouse, cm, true);
                }
                if (i >= NetConst.EquipGear1 && d != null)
                {
                    var gs = UiKit.InkStyle(11, TextAnchor.UpperLeft, false); gs.wordWrap = true;
                    GUI.Label(new Rect(lr.x, lr.yMax, lr.width, UiKit.Px(34)), GameSession.ItemDesc(st.Id), gs);
                }
            }

            // 인벤토리
            var ir = new Rect(er.xMax + gap, r.y, invW, h);
            UiKit.Card(ir, UiKit.Px(18));
            int used = 0; for (int i = 0; i < cap; i++) if (!GameSession.Inv[i].Empty) used++;
            GUI.Label(new Rect(ir.x + pad, ir.y + UiKit.Px(8), ir.width, UiKit.Px(30)), $"인벤토리  <size={UiKit.Px(14)}>{used}/{cap}</size>", RichInk(20));
            for (int i = 0; i < cap; i++)
            {
                var sr = new Rect(ir.x + pad + (i % cols) * (slot + gap), ir.y + head + (i / cols) * (slot + gap), slot, slot);
                Slot(sr, (byte)i, GameSession.Inv[i], !practice, mouse, cm);
            }
            var hint = UiKit.InkStyle(11, TextAnchor.MiddleCenter, false);
            GUI.Label(new Rect(ir.x, ir.yMax - UiKit.Px(30), ir.width, UiKit.Px(22)),
                      practice ? "연습장: 진열대 F로 장비 (정리는 온라인)" : "끌어서 옮기기 · 오른쪽 클릭 = 장착 · 창 밖 = 버리기 · Tab", hint);

            // 가방·에어드랍
            s_contOpen = cont;
            if (cont)
            {
                var info = cm.OpenContainer;
                var cr = new Rect(ir.xMax + gap, r.y, invW, h);
                s_contRect = cr;
                UiKit.Card(cr, UiKit.Px(18), null, info.Type == ContainerManager.TypeAirdrop ? new Color(1f, 0.55f, 0.1f) : new Color(0.55f, 0.38f, 0.2f));
                GUI.Label(new Rect(cr.x + pad, cr.y + UiKit.Px(8), cr.width, UiKit.Px(30)), info.Type == ContainerManager.TypeAirdrop ? "에어드랍" : "가방", UiKit.InkStyle(20, TextAnchor.MiddleLeft));
                if (GUI.Button(new Rect(cr.xMax - UiKit.Px(40), cr.y + UiKit.Px(8), UiKit.Px(30), UiKit.Px(28)), "X", UiKit.Sized(UiKit.Button, 16))) cm.CloseLoot();
                var items = cm.OpenContents.Items;
                for (int i = 0; i < items.Count; i++)
                {
                    var sr = new Rect(cr.x + pad + (i % cols) * (slot + gap), cr.y + head + (i / cols) * (slot + gap), slot, slot);
                    Slot(sr, (byte)(NetConst.LocContainer + i), items[i], true, mouse, cm);
                }
                GUI.enabled = items.Count > 0;
                if (GUI.Button(new Rect(cr.x + pad, cr.yMax - UiKit.Px(54), cr.width - pad * 2, UiKit.Px(36)), "모두 갖기", UiKit.Sized(UiKit.Button, 16)))
                    cm.Take(ContainerManager.ItemAll);
                GUI.enabled = true;
            }

            // 끌기 끝: 슬롯 밖에 놓음 → 가방 창이면 가방에, 아니면 취소
            if (s_drag != NoLoc && e.type == EventType.MouseUp && e.button == 0)
            {
                if (cont && s_contRect.Contains(mouse) && s_drag < NetConst.LocContainer) Move(s_drag, NetConst.LocContAny, cm);
                else if (!r.Contains(mouse) && s_drag < NetConst.LocContainer && !practice) Move(s_drag, NetConst.LocGround, cm);     // v17 창 밖 = 바닥에 버리기
                else if (ir.Contains(mouse) && s_drag >= NetConst.LocEquip) Move(s_drag, NetConst.LocInvAny, cm);
                s_drag = NoLoc;
                e.Use();
            }
            if (s_drag != NoLoc && (mouse - s_dragFrom).sqrMagnitude > 16f)
            {
                var gr = new Rect(mouse.x - slot * 0.4f, mouse.y - slot * 0.4f, slot * 0.8f, slot * 0.8f);
                UiKit.Round(gr, new Color(1f, 1f, 1f, 0.75f), UiKit.Px(8));
                GUI.Label(gr, Short(s_dragStack.Id), UiKit.InkStyle(12));
            }
            else if (s_hover != 0)
            {
                // 설명 (마우스 오른쪽 아래, 화면 안으로)
                string nm = GameSession.ItemName(s_hover), ds = GameSession.ItemDesc(s_hover);
                var hs = UiKit.InkStyle(13, TextAnchor.UpperLeft, false); hs.wordWrap = true;
                float tw = UiKit.Px(270), th = UiKit.Px(36) + hs.CalcHeight(new GUIContent(ds), tw - UiKit.Px(20));
                var tr = new Rect(Mathf.Min(mouse.x + UiKit.Px(16), Screen.width - tw - 4), Mathf.Min(mouse.y + UiKit.Px(16), Screen.height - th - 4), tw, th);
                UiKit.Card(tr, UiKit.Px(10));
                GUI.Label(new Rect(tr.x + UiKit.Px(10), tr.y + UiKit.Px(5), tw, UiKit.Px(22)), nm, UiKit.InkStyle(15, TextAnchor.MiddleLeft));
                hs = UiKit.InkStyle(13, TextAnchor.UpperLeft, false); hs.wordWrap = true;
                GUI.Label(new Rect(tr.x + UiKit.Px(10), tr.y + UiKit.Px(28), tw - UiKit.Px(20), th), ds, hs);
            }
            return true;
        }

        static GUIStyle RichInk(float size) { var s = UiKit.InkStyle(size, TextAnchor.MiddleLeft); s.richText = true; return s; }

        static void Move(byte from, byte to, ContainerManager cm)
        {
            if (from == to) return;
            uint cid = cm != null && cm.OpenContainer != null ? cm.OpenContainer.Id : 0u;
            GameSession.SendItemMove(from, to, 0, cid);
        }

        static string Short(byte id)
        {
            string n = GameSession.ItemName(id);
            return n.Replace(" - ", "\n").Replace("방탄복 ", "방탄복\n").Replace("가방 ", "가방\n").Replace("화력 ", "화력\n").Replace("균형 ", "균형\n").Replace("속사 ", "속사\n").Replace("(", "\n(");
        }

        static Color CatColor(byte id)
        {
            return Color.Lerp(GroundItemManager.ColorOf(id), Color.white, 0.55f);      // v17: 바닥 아이템과 같은 색
        }

        static void Slot(Rect sr, byte loc, GameSession.ItemStack st, bool interactive, Vector2 mouse, ContainerManager cm, bool small = false)
        {
            bool hover = sr.Contains(mouse);
            if (hover && !st.Empty) s_hover = st.Id;
            bool dragging = s_drag == loc && (mouse - s_dragFrom).sqrMagnitude > 16f;
            var bg = st.Empty ? new Color(0f, 0f, 0f, hover && s_drag != NoLoc ? 0.16f : 0.07f) : CatColor(st.Id);
            if (dragging) bg.a *= 0.4f;
            UiKit.Round(sr, bg, UiKit.Px(10));
            if (hover && interactive) UiKit.RoundPanel(sr, new Color(0, 0, 0, 0), UiKit.MintDark, UiKit.Px(10), Mathf.Max(2f, UiKit.Px(2)));
            if (!st.Empty)
            {
                string label = Short(st.Id);
                if (small) GUI.Label(sr, GameSession.ItemName(st.Id).Substring(0, 1), UiKit.InkStyle(13));      // 악세서리 칸: 첫 글자 (설명은 마우스 올림)
                else GUI.Label(new Rect(sr.x + 1, sr.y + 1, sr.width - 2, sr.height - UiKit.Px(st.Count > 1 ? 14 : 4)), label, UiKit.InkStyle(label.Length > 9 ? 9 : label.Length > 6 ? 11 : 13));
                var d = GameSession.Item(st.Id);
                if (!small && (st.Count > 1 || (d != null && d.Stack > 1)))
                    GUI.Label(new Rect(sr.x, sr.yMax - UiKit.Px(18), sr.width - UiKit.Px(6), UiKit.Px(16)), $"x{st.Count}", UiKit.InkStyle(12, TextAnchor.MiddleRight));
                if (d != null && d.Cat == NetConst.CatVest && d.V2 > 0)
                    UiKit.PillBar(new Rect(sr.x + UiKit.Px(6), sr.yMax - UiKit.Px(9), sr.width - UiKit.Px(12), UiKit.Px(5)), Mathf.Clamp01(st.Dur / (float)d.V2), new Color(0.3f, 0.55f, 1f), UiKit.Track);
            }
            if (!interactive) return;
            var e = Event.current;
            if (!hover) return;
            if (e.type == EventType.MouseDown && !st.Empty)
            {
                if (e.button == 1 || e.clickCount >= 2) { Move(loc, NetConst.LocAuto, cm); s_drag = NoLoc; e.Use(); return; }
                if (e.button == 0) { s_drag = loc; s_dragStack = st; s_dragFrom = mouse; e.Use(); return; }
            }
            if (e.type == EventType.MouseUp && e.button == 0 && s_drag != NoLoc)
            {
                byte to = loc >= NetConst.LocContainer ? NetConst.LocContAny : loc;
                if (s_drag != loc && !(s_drag >= NetConst.LocContainer && to == NetConst.LocContAny)) Move(s_drag, to, cm);
                s_drag = NoLoc;
                e.Use();
            }
        }
    }
}
