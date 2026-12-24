using System;
using System.Collections.Generic;
using Blockov.Net;

namespace Blockov.Game
{
    /// <summary>
    /// 아이템 옮기기 규칙 (game-spec 34장): 서버 BattleItems.cpp(DoItemMove·AutoTarget·FitsEquip·FitsAcc·ApplyWeaponChange)와
    /// BattleLoot.cpp(HealCap·EnforceHealCaps)를 그대로 옮긴 것. 서버가 없는 연습장에서만 쓴다 — 온라인은 언제나 서버 결과(SC_INVENTORY)를 따른다.
    /// 서버 규칙을 고치면 여기도 고치고 server/GameServer/test/item_vectors.txt를 다시 만들어 Unity 메뉴 Blockov/Test/Item Vectors로 비교할 것.
    /// </summary>
    public static class ItemRules
    {
        const byte LocNone = 0xFD;
        const int MaxContainerItems = 40;

        /// <summary>한 사람의 장비 상태 (배열은 밖의 것을 그대로 쓴다)</summary>
        public sealed class State
        {
            public GameSession.ItemStack[] Equip, Inv;
            public byte Equipped;
        }

        static GameSession.ItemDef Item(byte id) => GameSession.Item(id);
        static bool IsInv(byte l) => l < NetConst.MaxInvSlots;
        static bool IsEquip(byte l) => l >= NetConst.LocEquip && l < NetConst.LocEquip + NetConst.EquipCount;
        static bool IsCont(byte l) => l >= NetConst.LocContainer && l < NetConst.LocContainer + MaxContainerItems;
        static bool IsAcc(byte l) => l >= NetConst.LocAcc && l < NetConst.LocAcc + NetConst.EquipCount * NetConst.AccSlots;
        static byte EquipLoc(int e) => (byte)(NetConst.LocEquip + e);
        static bool IsGunSlot(int e) => e == NetConst.EquipW1 || e == NetConst.EquipW2 || e == NetConst.EquipMain2;
        static int AccSlotCount(int e) => IsGunSlot(e) ? 2 : e == NetConst.EquipVest || e == NetConst.EquipBag ? 1 : 0;

        /// <summary>복사 (악세서리 배열을 나눠 갖지 않게). 빈 것은 완전히 빈 값으로</summary>
        public static GameSession.ItemStack Copy(GameSession.ItemStack s)
        {
            if (s.Empty) return default;
            var acc = new byte[NetConst.AccSlots];
            if (s.Acc != null) Array.Copy(s.Acc, acc, Math.Min(acc.Length, s.Acc.Length));
            s.Acc = acc;
            return s;
        }
        public static GameSession.ItemStack Make(byte id, int count, ushort dur = 0) => new GameSession.ItemStack { Id = id, Count = (byte)count, Dur = dur, Acc = new byte[NetConst.AccSlots] };
        static GameSession.ItemStack WithCount(GameSession.ItemStack s, int n) { s.Count = (byte)n; return Copy(s); }

        public static int Capacity(State p)
        {
            int cap = GameSession.InventoryBaseSlots;
            var d = p.Equip[NetConst.EquipBag].Empty ? null : Item(p.Equip[NetConst.EquipBag].Id);
            if (d != null && d.Cat == NetConst.CatBag) cap += d.V1;
            return Math.Max(0, Math.Min(cap, NetConst.MaxInvSlots));
        }

        static int CountItem(State p, byte id)
        {
            int n = 0;
            foreach (var s in p.Inv) if (!s.Empty && s.Id == id) n += s.Count;
            var t = p.Equip[NetConst.EquipThrow];
            return !t.Empty && t.Id == id ? n + t.Count : n;
        }

        static int HealCap(State p, GameSession.ItemDef d)
        {
            if (d == null || d.Cat != NetConst.CatHeal || d.Level == 0) return -1;
            int cap = d.Stack;
            var bag = p.Equip[NetConst.EquipBag];
            var b = bag.Empty || bag.Acc == null || bag.Acc[0] == 0 ? null : Item(bag.Acc[0]);
            if (b == null || b.Cat != NetConst.CatAccBag) return cap;
            if (b.V1 == GameSession.Fx.BagCollector) return d.Level == 1 ? cap + b.V2 : 0;
            if ((b.V1 == GameSession.Fx.BagFish && d.Level == 1) || (b.V1 == GameSession.Fx.BagSquid && d.Level == 2) || (b.V1 == GameSession.Fx.BagShrimp && d.Level == 3)) cap += b.V2;
            return cap;
        }

        static int AddToInventory(State p, byte id, int count, ushort dur)
        {
            var d = Item(id);
            if (d == null || count <= 0 || d.Cat == NetConst.CatGun) return count;
            int over = 0, hc = HealCap(p, d);
            if (hc >= 0)
            {
                int can = Math.Max(0, hc - CountItem(p, id));
                if (count > can) { over = count - can; count = can; }
            }
            int cap = Capacity(p);
            if (d.Stack > 1)
                for (int i = 0; i < cap && count > 0; i++)
                {
                    if (p.Inv[i].Id != id || p.Inv[i].Count >= d.Stack) continue;
                    int m = Math.Min(count, d.Stack - p.Inv[i].Count);
                    p.Inv[i].Count += (byte)m;
                    count -= m;
                }
            for (int i = 0; i < cap && count > 0; i++)
            {
                if (!p.Inv[i].Empty) continue;
                int m = Math.Min(count, d.Stack);
                p.Inv[i] = Make(id, m, dur);
                count -= m;
            }
            return count + over;
        }

        static bool FitsEquip(State p, GameSession.ItemDef d, int e, int fromEquip)
        {
            if (d == null) return false;
            GameSession.Weapons.TryGetValue(d.Id, out var w);
            if (d.Cat != NetConst.CatGun) w = null;
            if (e == NetConst.EquipW1 || e == NetConst.EquipMain2) return w != null && w.Slot == GameSession.SlotSpecial;
            if (e == NetConst.EquipW2) return w != null && w.Slot == GameSession.SlotPistol;
            if (e == NetConst.EquipThrow) return d.Cat == NetConst.CatThrow;
            if (e == NetConst.EquipVest) return d.Cat == NetConst.CatVest;
            if (e == NetConst.EquipBag) return d.Cat == NetConst.CatBag;
            if (e != NetConst.EquipGear1 && e != NetConst.EquipGear2) return false;
            // 보조장비: 같은 부위 두 개는 안 된다 (두 칸끼리 맞바꾸기는 된다)
            if (d.Cat != NetConst.CatGear) return false;
            int other = e == NetConst.EquipGear1 ? NetConst.EquipGear2 : NetConst.EquipGear1;
            if (fromEquip == other) return true;
            var o = p.Equip[other].Empty ? null : Item(p.Equip[other].Id);
            return o == null || o.V1 / 10 != d.V1 / 10;
        }

        static byte[] AccArray(State p, int e) => AccSlotCount(e) == 0 || p.Equip[e].Empty ? null : p.Equip[e].Acc;

        static bool AccFitsGun(GameSession.ItemDef d, WeaponDef w)
        {
            if (d.Cat != NetConst.CatAcc || w.Cls == 0) return false;
            switch (d.V1)
            {
                case GameSession.Fx.Damage: case GameSession.Fx.Cooldown: case GameSession.Fx.Incendiary: case GameSession.Fx.Detonate: case GameSession.Fx.Sticky: return true;
                case GameSession.Fx.Choke: return w.Cls == 2;
                case GameSession.Fx.SniperRapid: return w.Cls == 3;
                case GameSession.Fx.MgLight: return w.Cls == 4;
                case GameSession.Fx.LauncherDirect: case GameSession.Fx.LauncherLob: return w.Cls == 6;
                case GameSession.Fx.PistolQuickdraw: case GameSession.Fx.PistolMobile: case GameSession.Fx.PistolTaser: return w.Cls == 1;
                case GameSession.Fx.RifleMobile: return w.Cls == 5;
                default: return false;
            }
        }

        static bool FitsAcc(State p, GameSession.ItemDef d, int e, int k)
        {
            var acc = AccArray(p, e);
            if (d == null || acc == null || k < 0 || k >= AccSlotCount(e)) return false;
            if (e == NetConst.EquipVest) return d.Cat == NetConst.CatAccVest;
            if (e == NetConst.EquipBag) return d.Cat == NetConst.CatAccBag;
            if (!GameSession.Weapons.TryGetValue(p.Equip[e].Id, out var w) || !AccFitsGun(d, w)) return false;
            for (int i = 0; i < AccSlotCount(e); i++)
            {
                var o = i == k || acc[i] == 0 ? null : Item(acc[i]);
                if (o == null) continue;
                if (o.V1 == d.V1) return false;
                if ((o.V1 == GameSession.Fx.LauncherDirect && d.V1 == GameSession.Fx.LauncherLob) || (o.V1 == GameSession.Fx.LauncherLob && d.V1 == GameSession.Fx.LauncherDirect)) return false;
            }
            return true;
        }

        static bool Read(State p, List<GameSession.ItemStack> c, byte loc, out GameSession.ItemStack o)
        {
            o = default;
            if (IsInv(loc)) { if (loc >= Capacity(p)) return false; o = Copy(p.Inv[loc]); return true; }
            if (IsEquip(loc)) { int e = loc - NetConst.LocEquip; o = Copy(p.Equip[e]); return e != NetConst.EquipW2 || !o.Empty; }
            if (IsAcc(loc))
            {
                int e = (loc - NetConst.LocAcc) / NetConst.AccSlots, k = (loc - NetConst.LocAcc) % NetConst.AccSlots;
                var acc = AccArray(p, e);
                if (acc == null || k >= AccSlotCount(e)) return false;
                if (acc[k] != 0) o = Make(acc[k], 1);
                return true;
            }
            if (IsCont(loc) && c != null)
            {
                int i = loc - NetConst.LocContainer;
                if (i < c.Count) o = Copy(c[i]);
                return i <= c.Count;
            }
            return false;
        }

        static void Write(State p, List<GameSession.ItemStack> c, byte loc, GameSession.ItemStack s)
        {
            s = Copy(s);
            if (IsInv(loc)) p.Inv[loc] = s;
            else if (IsEquip(loc)) p.Equip[loc - NetConst.LocEquip] = s;
            else if (IsAcc(loc))
            {
                int e = (loc - NetConst.LocAcc) / NetConst.AccSlots, k = (loc - NetConst.LocAcc) % NetConst.AccSlots;
                var acc = AccArray(p, e);
                if (acc != null && k < AccSlotCount(e)) acc[k] = s.Id;
            }
            else if (IsCont(loc) && c != null)
            {
                int i = loc - NetConst.LocContainer;
                if (i < c.Count) c[i] = s;
                else if (!s.Empty && c.Count < MaxContainerItems) c.Add(s);
            }
        }

        static bool ContainerAdd(List<GameSession.ItemStack> c, GameSession.ItemStack s)
        {
            var d = Item(s.Id);
            int stack = d != null ? d.Stack : 1, left = s.Count;
            if (stack > 1)
                for (int i = 0; i < c.Count && left > 0; i++)
                {
                    if (c[i].Id != s.Id || c[i].Count >= stack) continue;
                    int m = Math.Min(left, stack - c[i].Count);
                    c[i] = WithCount(c[i], c[i].Count + m);
                    left -= m;
                }
            if (left == 0) return true;
            if (c.Count >= MaxContainerItems) return false;
            c.Add(WithCount(s, left));
            return true;
        }

        static byte AutoTarget(State p, bool cont, byte from, GameSession.ItemDef d)
        {
            if (IsAcc(from)) return NetConst.LocInvAny;
            if (IsEquip(from)) return d.Cat != NetConst.CatGun ? NetConst.LocInvAny : cont ? NetConst.LocContAny : LocNone;
            bool inv = IsInv(from);
            switch (d.Cat)
            {
                case NetConst.CatGun:
                    if (GameSession.Weapons.TryGetValue(d.Id, out var w) && w.Slot == GameSession.SlotPistol) return EquipLoc(NetConst.EquipW2);
                    if (p.Equip[NetConst.EquipW1].Empty) return EquipLoc(NetConst.EquipW1);
                    if (p.Equip[NetConst.EquipMain2].Empty || p.Equipped == GameSession.SlotMain2) return EquipLoc(NetConst.EquipMain2);
                    return EquipLoc(NetConst.EquipW1);
                case NetConst.CatAcc: case NetConst.CatAccVest: case NetConst.CatAccBag:
                    // 끼울 수 있는 빈 칸 (들고 있는 총부터). 같은 효과의 낮은 등급이 있으면 바꿔 끼움
                    foreach (int e in new[] { GameSession.EquipIndexOf(p.Equipped), NetConst.EquipW1, NetConst.EquipMain2, NetConst.EquipW2, NetConst.EquipVest, NetConst.EquipBag })
                    {
                        var acc = AccArray(p, e);
                        for (int k = 0; acc != null && k < AccSlotCount(e); k++)
                        {
                            if (!FitsAcc(p, d, e, k)) continue;
                            var cur = acc[k] != 0 ? Item(acc[k]) : null;
                            if (cur == null || (cur.V1 == d.V1 && cur.Level < d.Level)) return (byte)(NetConst.LocAcc + e * NetConst.AccSlots + k);
                        }
                    }
                    return inv ? LocNone : NetConst.LocInvAny;
                case NetConst.CatGear:
                    for (int e = NetConst.EquipGear1; e <= NetConst.EquipGear2; e++)
                    {
                        if (!FitsEquip(p, d, e, -1)) continue;
                        var cur = p.Equip[e].Empty ? null : Item(p.Equip[e].Id);
                        if (cur == null || (cur.V1 == d.V1 && cur.Level < d.Level)) return EquipLoc(e);
                    }
                    if (inv) return EquipLoc(FitsEquip(p, d, NetConst.EquipGear1, -1) ? NetConst.EquipGear1 : NetConst.EquipGear2);
                    return NetConst.LocInvAny;
                case NetConst.CatThrow:
                {
                    var t = p.Equip[NetConst.EquipThrow];
                    if (inv || t.Empty || (t.Id == d.Id && t.Count < d.Stack)) return EquipLoc(NetConst.EquipThrow);
                    return NetConst.LocInvAny;
                }
                case NetConst.CatVest: return inv || p.Equip[NetConst.EquipVest].Empty ? EquipLoc(NetConst.EquipVest) : NetConst.LocInvAny;
                case NetConst.CatBag: return inv || p.Equip[NetConst.EquipBag].Empty ? EquipLoc(NetConst.EquipBag) : NetConst.LocInvAny;
                default: return IsCont(from) ? NetConst.LocInvAny : cont ? NetConst.LocContAny : LocNone;
            }
        }

        /// <summary>옮기기 (서버 DoItemMove). c = 열어 둔 가방(줍기·버리기는 임시 가방), 없으면 null. 안 되면 아무것도 바뀌지 않는다</summary>
        public static bool Move(State p, List<GameSession.ItemStack> c, byte from, byte to, int count)
        {
            if (from == NetConst.LocAuto || from == NetConst.LocInvAny || from == NetConst.LocContAny) return false;
            if (!Read(p, c, from, out var src) || src.Empty) return false;
            var sd = Item(src.Id);
            if (sd == null) return false;
            if (to == NetConst.LocAuto) to = AutoTarget(p, c != null, from, sd);
            if (to == from || to == LocNone) return false;
            if ((IsCont(to) || to == NetConst.LocContAny) && (c == null || IsCont(from))) return false;
            if ((IsInv(to) || to == NetConst.LocInvAny) && sd.Cat == NetConst.CatGun) return false;     // 총은 인벤토리에 넣지 않는다
            int n = count == 0 || count > src.Count ? src.Count : count;

            var equip0 = Array.ConvertAll(p.Equip, Copy);
            var inv0 = Array.ConvertAll(p.Inv, Copy);
            byte equipped0 = p.Equipped;
            var cont0 = c != null ? new List<GameSession.ItemStack>(c) : null;
            int healBefore = sd.Cat == NetConst.CatHeal ? CountItem(p, sd.Id) : 0;

            bool ok = TryMove(p, c, from, to, src, sd, n);
            if (ok)
            {
                // 가방 칸 수: 넘치면 앞으로 당기고, 그래도 넘치면 되돌린다
                int cap = Capacity(p), used = 0;
                bool beyond = false;
                for (int i = 0; i < p.Inv.Length; i++) if (!p.Inv[i].Empty) { used++; if (i >= cap) beyond = true; }
                if (used > cap) ok = false;
                if (p.Equip[NetConst.EquipW2].Empty && !equip0[NetConst.EquipW2].Empty) ok = false;      // 권총은 바꾸기만
                if (sd.Cat == NetConst.CatHeal)
                {
                    int hc = HealCap(p, sd), have = CountItem(p, sd.Id);
                    if (hc >= 0 && have > hc && have > healBefore) ok = false;
                }
                else if (beyond) Compact(p);
            }
            if (!ok)
            {
                Array.Copy(equip0, p.Equip, equip0.Length);
                Array.Copy(inv0, p.Inv, inv0.Length);
                p.Equipped = equipped0;
                if (c != null) { c.Clear(); c.AddRange(cont0); }
                return false;
            }
            if (c != null) c.RemoveAll(s => s.Empty);
            ApplyWeaponChange(p, equip0[NetConst.EquipW1].Id, equip0[NetConst.EquipMain2].Id, equip0[NetConst.EquipW2].Id);
            return true;
        }

        static bool TryMove(State p, List<GameSession.ItemStack> c, byte from, byte to, GameSession.ItemStack src, GameSession.ItemDef sd, int n)
        {
            if (to == NetConst.LocInvAny)
            {
                // 인벤토리 아무 곳: 원래 자리에서 빼고 합치기·빈 칸 (넣지 못한 것은 원래 자리에 남김)
                Write(p, c, from, default);
                int left = n;
                if (sd.Stack <= 1)
                {
                    int cap = Capacity(p);
                    for (int i = 0; i < cap && left > 0; i++) if (p.Inv[i].Empty) { p.Inv[i] = Copy(src); left = 0; }
                }
                else left = AddToInventory(p, src.Id, n, src.Dur);
                Write(p, c, from, WithCount(src, src.Count - n + left));
                return left < n;
            }
            if (to == NetConst.LocContAny)
            {
                if (!ContainerAdd(c, WithCount(src, n))) return false;
                Write(p, c, from, WithCount(src, src.Count - n));
                return true;
            }
            bool toEquip = IsEquip(to), toAcc = IsAcc(to), fromAcc = IsAcc(from);
            if (!IsInv(to) && !toEquip && !IsCont(to) && !toAcc) return false;
            int te = toEquip ? to - NetConst.LocEquip : -1, fe = IsEquip(from) ? from - NetConst.LocEquip : -1;
            int tae = toAcc ? (to - NetConst.LocAcc) / NetConst.AccSlots : -1, tak = toAcc ? (to - NetConst.LocAcc) % NetConst.AccSlots : -1;
            int fae = fromAcc ? (from - NetConst.LocAcc) / NetConst.AccSlots : -2, fak = fromAcc ? (from - NetConst.LocAcc) % NetConst.AccSlots : -1;
            if (toEquip && !FitsEquip(p, sd, te, fe)) return false;
            if (toAcc && !FitsAcc(p, sd, tae, tak) && !(tae == fae && tak < AccSlotCount(tae))) return false;
            if (IsInv(to) && to >= Capacity(p)) return false;
            if (!Read(p, c, to, out var dst)) return false;
            if (dst.Empty)
            {
                int m = (toEquip && te != NetConst.EquipThrow) || toAcc ? 1 : n;
                Write(p, c, from, WithCount(src, src.Count - m));
                Write(p, c, to, WithCount(src, m));
                return true;
            }
            if (dst.Id == src.Id && sd.Stack > 1)
            {
                int m = Math.Min(n, sd.Stack - dst.Count);
                if (m <= 0) return false;
                Write(p, c, to, WithCount(dst, dst.Count + m));
                Write(p, c, from, WithCount(src, src.Count - m));
                return true;
            }
            // 바꾸기: 통째로만, 상대 묶음이 원래 자리에 들어갈 수 있어야 한다
            var dd = Item(dst.Id);
            if (dd == null || n != src.Count) return false;
            if (fe >= 0 && !FitsEquip(p, dd, fe, te)) return false;
            if (fromAcc && tae != fae && !FitsAcc(p, dd, fae, fak)) return false;
            if (IsInv(from) && dd.Cat == NetConst.CatGun) return false;
            Write(p, c, from, dst);
            Write(p, c, to, src);
            return true;
        }

        static void Compact(State p)
        {
            int w = 0;
            for (int i = 0; i < p.Inv.Length; i++)
            {
                if (p.Inv[i].Empty) { p.Inv[i] = default; continue; }
                if (i != w) { p.Inv[w] = p.Inv[i]; p.Inv[i] = default; }
                w++;
            }
        }

        static byte GunOf(State p, byte slot) => p.Equip[GameSession.EquipIndexOf(slot)].Id;

        /// <summary>들고 있던 칸이 비면 다른 주무기 → 권총, 주무기가 하나도 없다가 생기면 바로 장착, 1번을 바꾸면 1번을 든다</summary>
        static void ApplyWeaponChange(State p, byte prevW1, byte prevM2, byte prevPistol)
        {
            byte w1 = p.Equip[NetConst.EquipW1].Id, m2 = p.Equip[NetConst.EquipMain2].Id;
            if (w1 == prevW1 && m2 == prevM2 && p.Equip[NetConst.EquipW2].Id == prevPistol) return;
            byte best = w1 != 0 ? GameSession.SlotSpecial : m2 != 0 ? GameSession.SlotMain2 : GameSession.SlotPistol;
            if (prevW1 == 0 && prevM2 == 0 && p.Equipped == GameSession.SlotPistol) p.Equipped = best;
            else if (w1 != prevW1 && prevW1 != 0 && w1 != 0 && w1 != prevM2) p.Equipped = GameSession.SlotSpecial;
            if (GunOf(p, p.Equipped) == 0) p.Equipped = best;
        }

        /// <summary>물고기·오징어·새우 소지 상한을 넘은 것을 빼서 dropped에 넣는다 (어항을 뺐을 때)</summary>
        public static void EnforceHealCaps(State p, List<GameSession.ItemStack> dropped)
        {
            foreach (var d in GameSession.Items.Values)
            {
                int cap = HealCap(p, d);
                if (cap < 0) continue;
                int over = CountItem(p, d.Id) - cap;
                if (over <= 0) continue;
                int left = over;
                for (int i = p.Inv.Length - 1; i >= 0 && left > 0; i--)
                {
                    if (p.Inv[i].Empty || p.Inv[i].Id != d.Id) continue;
                    int m = Math.Min(left, p.Inv[i].Count);
                    p.Inv[i] = WithCount(p.Inv[i], p.Inv[i].Count - m);
                    left -= m;
                }
                dropped.Add(Make(d.Id, Math.Min(over, 99)));
            }
        }

        ////////////////////////////////////////////////////////////////
        // 서버 비교 (test/item_vectors_gen.cpp가 만든 줄: 동작|성공|상태|가방에 남은 것|상한 초과로 떨어진 것)
        ////////////////////////////////////////////////////////////////
        static string Str(GameSession.ItemStack s) => s.Empty ? "-" : $"{s.Id}.{s.Count}.{s.Dur}.{(s.Acc != null ? s.Acc[0] : 0)}.{(s.Acc != null ? s.Acc[1] : 0)}";
        static string Str(List<GameSession.ItemStack> l) { string o = ""; foreach (var s in l) o += Str(s) + ","; return o; }
        static string Str(State p)
        {
            var sb = new System.Text.StringBuilder().Append(p.Equipped);
            foreach (var s in p.Equip) sb.Append(',').Append(Str(s));
            sb.Append('/');
            for (int i = 0; i < p.Inv.Length; i++) if (!p.Inv[i].Empty) sb.Append(i).Append(':').Append(Str(p.Inv[i])).Append(',');
            return sb.ToString();
        }

        /// <summary>벡터 전체를 돌려 다른 줄 수를 돌려준다 (GameSession.Items·Weapons가 채워져 있어야 한다)</summary>
        public static int RunVectors(string text, out string report)
        {
            int fails = 0, n = 0;
            var sb = new System.Text.StringBuilder();
            State p = null;
            foreach (var raw in text.Split('\n'))
            {
                var f = raw.TrimEnd('\r').Split('|');
                if (f.Length < 5 && !(f.Length == 4 && f[0] == "R") || f[0].Length == 0) continue;
                var a = f[0].Split(' ');
                byte B(int i) => byte.Parse(a[i]);
                var left = new List<GameSession.ItemStack>();
                var over = new List<GameSession.ItemStack>();
                bool ok = true;
                switch (a[0])
                {
                    case "R":
                        p = new State { Equip = new GameSession.ItemStack[NetConst.EquipCount], Inv = new GameSession.ItemStack[NetConst.MaxInvSlots], Equipped = GameSession.SlotPistol };
                        p.Equip[NetConst.EquipW2] = Make(1, 1);
                        continue;
                    case "P": left.Add(Make(B(1), B(2), ushort.Parse(a[3]))); ok = Move(p, left, NetConst.LocContainer, NetConst.LocAuto, 0); break;
                    case "D": ok = Move(p, left, B(1), NetConst.LocContAny, B(2)); break;
                    case "W": ok = GunOf(p, B(1)) != 0; if (ok) p.Equipped = B(1); break;
                    case "M": ok = Move(p, null, B(1), B(2), B(3)); break;
                }
                if (ok) EnforceHealCaps(p, over);
                n++;
                string got = $"{(ok ? 1 : 0)}|{Str(p)}|{Str(left)}|{Str(over)}", want = $"{f[1]}|{f[2]}|{f[3]}|{f[4]}";
                if (got == want) continue;
                if (++fails <= 10) sb.Append($"  FAIL #{n} {f[0]}\n    서버 {want}\n    클라 {got}\n");
            }
            if (n == 0) fails = 1;
            report = $"[ItemRules] {(fails == 0 ? "ALL PASS" : fails + " FAIL")} ({n} ops)\n" + sb;
            return fails;
        }
    }
}
