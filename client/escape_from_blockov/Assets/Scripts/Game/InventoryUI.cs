using Blockov.Net;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v16 장비창·인벤토리·가방 창 (game-spec 29.2). GameHUD.OnGUI에서 그린다 (IMGUI).
    ///  - Tab: 장비창 + 인벤토리. 가방·에어드랍을 열면(F) 오른쪽에 가방 칸이 함께 열린다
    ///  - 끌어다 놓기 = CS_ITEM_MOVE(From, To), 오른쪽 클릭·두 번 클릭 = 알아서(장착·줍기·넣기), 가방 칸 빈 곳에 놓기 = 가방에 넣기
    ///  - 결과는 서버 SC_INVENTORY·SC_CONTAINER_CONTENTS로만 바뀐다 (예측 없음)
    ///  - 악세서리 칸은 자리만 (목록이 정해지면 채운다)
    /// </summary>
    public static class InventoryUI
    {
        const byte NoLoc = 0xFD;
        static byte s_drag = NoLoc;
        static GameSession.ItemStack s_dragStack;
        static Vector2 s_dragFrom;
        static Rect s_contRect;
        static bool s_contOpen;

        static readonly string[] EquipLabel = { "주무기", "권총", "투척", "방탄복", "가방" };

        /// <summary>창을 그린다. 보이면 true (window = 마우스 판정용 전체 영역)</summary>
        public static bool Draw(GameController gc, out Rect window)
        {
            window = default;
            var cm = gc.Containers;
            bool cont = cm != null && cm.OpenContainer != null && cm.OpenContents != null;
            if (!gc.ShowInventory && !cont) { s_drag = NoLoc; return false; }

            float slot = UiKit.Px(64), gap = UiKit.Px(8), pad = UiKit.Px(16), head = UiKit.Px(44);
            int cols = 4;
            float equipW = UiKit.Px(300);
            float invW = cols * slot + (cols - 1) * gap + pad * 2;
            int cap = Mathf.Clamp(GameSession.Capacity, 0, NetConst.MaxInvSlots);
            int invRows = Mathf.Max(2, (cap + cols - 1) / cols);
            float equipH = head + NetConst.EquipCount * (slot + gap) + pad;
            float invH = head + invRows * (slot + gap) + pad + UiKit.Px(30);
            int contN = cont ? cm.OpenContents.Items.Count : 0;
            int contRows = Mathf.Max(2, (contN + 1 + cols - 1) / cols);
            float contH = head + contRows * (slot + gap) + pad + UiKit.Px(54);
            float h = Mathf.Max(equipH, Mathf.Max(invH, cont ? contH : 0f));
            float w = equipW + invW + (cont ? invW + gap : 0f) + gap;
            var r = new Rect((Screen.width - w) * 0.5f, Mathf.Max(UiKit.Px(70), (Screen.height - h) * 0.5f - UiKit.Px(40)), w, h);
            window = r;

            var e = Event.current;
            Vector2 mouse = e.mousePosition;
            bool practice = GameSession.Practice;

            // 장비
            var er = new Rect(r.x, r.y, equipW, h);
            UiKit.Card(er, UiKit.Px(18));
            GUI.Label(new Rect(er.x + pad, er.y + UiKit.Px(8), er.width, UiKit.Px(30)), "장비", UiKit.InkStyle(20, TextAnchor.MiddleLeft));
            for (int i = 0; i < NetConst.EquipCount; i++)
            {
                var sr = new Rect(er.x + pad, er.y + head + i * (slot + gap), slot, slot);
                var st = GameSession.Equip[i];
                if (i == NetConst.EquipW2 && st.Empty) st = new GameSession.ItemStack { Id = GameSession.PistolWeaponId, Count = 1 };
                Slot(sr, (byte)(NetConst.LocEquip + i), st, !practice && i != NetConst.EquipW2, mouse, cm);
                var lr = new Rect(sr.xMax + gap, sr.y, er.xMax - sr.xMax - gap - pad, UiKit.Px(24));
                string sub = EquipLabel[i];
                if (i == NetConst.EquipVest && !st.Empty) { var d = GameSession.Item(st.Id); if (d != null) sub += $"  <size={UiKit.Px(12)}>-{d.V1}% · {st.Dur}/{d.V2}</size>"; }
                if (i == NetConst.EquipBag && !st.Empty) { var d = GameSession.Item(st.Id); if (d != null) sub += $"  <size={UiKit.Px(12)}>+{d.V1}칸</size>"; }
                var ls = UiKit.InkStyle(15, TextAnchor.MiddleLeft); ls.richText = true;
                GUI.Label(lr, sub, ls);
                // 악세서리 칸 (자리만): 총·방탄복·가방
                if (i != NetConst.EquipThrow)
                {
                    float a = UiKit.Px(22);
                    for (int k = 0; k < NetConst.AccSlots; k++)
                    {
                        var ar = new Rect(lr.x + k * (a + UiKit.Px(5)), lr.yMax + UiKit.Px(8), a, a);
                        UiKit.Round(ar, new Color(0f, 0f, 0f, 0.08f), UiKit.Px(5));
                        byte acc = st.Acc != null && k < st.Acc.Length ? st.Acc[k] : (byte)0;
                        if (acc != 0) UiKit.Round(new Rect(ar.x + 3, ar.y + 3, ar.width - 6, ar.height - 6), UiKit.Gold, UiKit.Px(4));
                    }
                    if (i == NetConst.EquipW1)
                    {
                        var hs = UiKit.InkStyle(10, TextAnchor.MiddleLeft, false);
                        GUI.Label(new Rect(lr.x + 4 * (a + UiKit.Px(5)), lr.yMax + UiKit.Px(8), UiKit.Px(80), a), "악세서리", hs);
                    }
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
                      practice ? "연습장: 진열대 F로 장비 (정리는 온라인)" : "끌어서 옮기기 · 오른쪽 클릭 = 장착/줍기 · Tab 닫기", hint);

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
                s_drag = NoLoc;
                e.Use();
            }
            if (s_drag != NoLoc && (mouse - s_dragFrom).sqrMagnitude > 16f)
            {
                var gr = new Rect(mouse.x - slot * 0.4f, mouse.y - slot * 0.4f, slot * 0.8f, slot * 0.8f);
                UiKit.Round(gr, new Color(1f, 1f, 1f, 0.75f), UiKit.Px(8));
                GUI.Label(gr, Short(s_dragStack.Id), UiKit.InkStyle(12));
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
            return n.Replace("방탄복 ", "방탄복\n").Replace("가방 ", "가방\n");
        }

        static Color CatColor(byte id)
        {
            var d = GameSession.Item(id);
            if (d == null) return new Color(0.85f, 0.85f, 0.85f);
            switch (d.Cat)
            {
                case NetConst.CatGun: return new Color(0.82f, 0.86f, 0.92f);
                case NetConst.CatThrow: return id == 8 ? new Color(0.86f, 0.86f, 0.88f) : new Color(0.78f, 0.88f, 0.72f);
                case NetConst.CatHeal: return new Color(0.98f, 0.86f, 0.86f);
                case NetConst.CatVest: return new Color(0.75f, 0.82f, 0.98f);
                case NetConst.CatBag: return new Color(0.92f, 0.82f, 0.66f);
                default: return new Color(0.98f, 0.92f, 0.65f);
            }
        }

        static void Slot(Rect sr, byte loc, GameSession.ItemStack st, bool interactive, Vector2 mouse, ContainerManager cm)
        {
            bool hover = sr.Contains(mouse);
            bool dragging = s_drag == loc && (mouse - s_dragFrom).sqrMagnitude > 16f;
            var bg = st.Empty ? new Color(0f, 0f, 0f, hover && s_drag != NoLoc ? 0.16f : 0.07f) : CatColor(st.Id);
            if (dragging) bg.a *= 0.4f;
            UiKit.Round(sr, bg, UiKit.Px(10));
            if (hover && interactive) UiKit.RoundPanel(sr, new Color(0, 0, 0, 0), UiKit.MintDark, UiKit.Px(10), Mathf.Max(2f, UiKit.Px(2)));
            if (!st.Empty)
            {
                GUI.Label(new Rect(sr.x + 2, sr.y + 2, sr.width - 4, sr.height - UiKit.Px(14)), Short(st.Id), UiKit.InkStyle(st.Id == 0 ? 12 : 13));
                var d = GameSession.Item(st.Id);
                if (st.Count > 1 || (d != null && d.Stack > 1))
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
