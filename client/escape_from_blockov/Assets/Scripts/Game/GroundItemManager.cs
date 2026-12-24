using System.Collections.Generic;
using Blockov.Net;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Blockov.Game
{
    /// <summary>
    /// v17 바닥 아이템 (game-spec 33.7): 서버가 3x3 섹터 시야의 것을 보내고(SC_GROUND_CREATE/DELETE), F를 누르면 가장 가까운 것을 줍는다(CS_PICKUP).
    ///  - 줍기 결과(장착·인벤토리·바꿔 든 총이 바닥에)는 서버가 정한다. 화면은 삭제·생성 패킷으로만 바뀐다
    ///  - 한 번에 수백 개가 올 수 있어 모양은 45m 안의 것만 만든다 (50m 밖이면 없앰)
    ///  - 가방이 더 가까우면 F는 가방 (ContainerManager.Target)
    /// </summary>
    public sealed class GroundItemManager : MonoBehaviour
    {
        public sealed class Info
        {
            public uint Id;
            public GameSession.ItemStack S;
            public Vector2 Pos;
            public Transform View;
            /// <summary>카메라를 보는 아이콘 (아이콘이 없는 아이템이면 null)</summary>
            public Transform Icon;
            public float Y;
            /// <summary>연습장 전시품: 주워도 그대로 남는다</summary>
            public bool Display;
            /// <summary>이 시각(Time.time)에 사라짐 (연습장에서 버린 것, 0 = 계속. 온라인은 서버가 지운다)</summary>
            public float ExpireAt;
        }

        public const float ShowDistance = 45f, HideDistance = 50f, LabelDistance = 5f;
        /// <summary>이번 프레임 F가 가방·살리기 몫 (ContainerManager가 정함)</summary>
        public static bool TargetBlocked;

        readonly Dictionary<uint, Info> _items = new Dictionary<uint, Info>();
        public int Count => _items.Count;
        /// <summary>F 대상 (2.5m 안 가장 가까운 것)</summary>
        public Info Nearest { get; private set; }
        public float NearestDistance { get; private set; } = float.MaxValue;

        GameController _gc;
        float _nextScan, _lastPick = -10f;
        readonly List<Info> _near = new List<Info>();

        void Awake() { _gc = GetComponent<GameController>(); TargetBlocked = false; }
        void OnDestroy() => Clear();

        void Clear()
        {
            foreach (var i in _items.Values) if (i.View != null) Destroy(i.View.gameObject);
            _items.Clear();
            _near.Clear();
            Nearest = null;
            NearestDistance = float.MaxValue;
        }

        public void OnCreate(PacketReader r)
        {
            int n = r.ReadByte();
            for (int k = 0; k < n; k++)
            {
                var i = new Info { Id = r.ReadUInt32() };
                i.S = new GameSession.ItemStack { Id = r.ReadByte(), Count = r.ReadByte(), Dur = r.ReadUInt16(), Acc = new[] { r.ReadByte(), r.ReadByte() } };
                i.Pos = new Vector2(r.ReadUInt16() / 20f, r.ReadUInt16() / 20f);
                Remove(i.Id);
                _items[i.Id] = i;
            }
            _nextScan = 0f;
        }

        /// <summary>연습장(PracticeRange): 서버 없이 바닥에 놓는다</summary>
        public void PlaceLocal(GameSession.ItemStack s, Vector2 pos, bool display, float life = 0f)
        {
            uint id = (uint)_items.Count + 1;
            while (_items.ContainsKey(id)) id++;
            _items[id] = new Info { Id = id, S = s, Pos = pos, Display = display, ExpireAt = life > 0f ? Time.time + life : 0f };
            _nextScan = 0f;
        }
        public void RemoveLocal(uint id) => Remove(id);

        public void OnDelete(PacketReader r)
        {
            int n = r.ReadByte();
            if (n == 0) { Clear(); return; }
            for (int k = 0; k < n; k++) Remove(r.ReadUInt32());
        }

        void Remove(uint id)
        {
            if (!_items.TryGetValue(id, out var i)) return;
            if (i.View != null) Destroy(i.View.gameObject);
            _items.Remove(id);
            _near.Remove(i);
            if (Nearest == i) { Nearest = null; NearestDistance = float.MaxValue; }
        }

        void Update()
        {
            Vector3 c = _gc != null && _gc.Rig != null && _gc.Rig.Target != null ? _gc.Rig.Target.position : Vector3.zero;
            var me = new Vector2(c.x, c.z);
            if (Time.time >= _nextScan)
            {
                // 0.2초마다: 가까운 것만 모양을 만들고, 이름표 후보를 모은다
                _nextScan = Time.time + 0.2f;
                _near.Clear();
                uint gone = 0;
                foreach (var i in _items.Values) if (i.ExpireAt > 0f && Time.time >= i.ExpireAt) { gone = i.Id; break; }
                if (gone != 0) Remove(gone);
                foreach (var i in _items.Values)
                {
                    float d2 = (i.Pos - me).sqrMagnitude;
                    if (i.View == null && d2 < ShowDistance * ShowDistance) i.View = Build(i);
                    else if (i.View != null && d2 > HideDistance * HideDistance) { Destroy(i.View.gameObject); i.View = null; }
                    if (d2 < (LabelDistance + 2f) * (LabelDistance + 2f)) _near.Add(i);
                }
            }

            Nearest = null;
            NearestDistance = float.MaxValue;
            var local = _gc != null ? _gc.Local : null;
            if (local == null || _gc.LocalDead || local.IsDowned || local.Falling) return;
            foreach (var i in _near)
            {
                float d = Vector2.Distance(i.Pos, local.Position);
                if (d <= GameSession.InteractRange && d < NearestDistance) { NearestDistance = d; Nearest = i; }
            }
            if (Nearest == null || TargetBlocked) return;
            var range = GameSession.Practice ? PracticeRange.Instance : null;
            if (range != null && range.RackDistance < NearestDistance) return;      // 진열대가 더 가까우면 F는 진열대

            bool press = false;
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            press = kb != null && local.InputEnabled && kb.fKey.wasPressedThisFrame && !WebTextInput.IsOpen;
#endif
            if (TouchControls.Active && local.InputEnabled) press |= TouchControls.Instance.InteractPressed;
            if (!press || Time.time - _lastPick < 0.1f || local.IsRolling || NetworkManager.Instance == null) return;
            if (_gc.Containers != null && _gc.Containers.OpenContainer != null) return;      // 가방 창이 열려 있으면 F = 창 닫기
            _lastPick = Time.time;
            if (range != null) { range.Pickup(Nearest); return; }
            NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_PICKUP).WriteUInt32(Nearest.Id));
            SoundManager.Play(SoundManager.Rack, 0.6f);
        }

        /// <summary>아이콘이 카메라를 보게 돌린다</summary>
        void LateUpdate()
        {
            if (_gc == null || _gc.Rig == null) return;
            var rot = _gc.Rig.transform.rotation;
            foreach (var i in _items.Values) if (i.View != null && i.Icon != null) i.Icon.rotation = rot;
        }

        ////////////////////////////////////////////////////////////////
        // 모양: 아이콘(ItemIcons, 총 1.15m · 나머지 0.85m) + 옅은 받침. 아이콘이 없는 아이템만 예전 상자 모양:
        // 총 = 무기군 크기의 상자(화력 빨강 · 균형 회색 · 속사 파랑), 나머지 = 종류 색 작은 상자. 밑에 옅은 받침
        ////////////////////////////////////////////////////////////////
        static MaterialPropertyBlock s_mpb;
        static Transform Build(Info i)
        {
            var root = new GameObject("Ground_" + i.Id).transform;
            i.Y = ObstacleMap.FloorAt(Mathf.FloorToInt(i.Pos.x), Mathf.FloorToInt(i.Pos.y));
            root.position = new Vector3(i.Pos.x, i.Y, i.Pos.y);
            root.rotation = Quaternion.Euler(0f, i.Id * 47 % 360, 0f);
            var d = GameSession.Item(i.S.Id);
            byte cat = d != null ? d.Cat : (byte)0;
            var col = ColorOf(i.S.Id);
            float size = cat == NetConst.CatGun ? 1.15f : 0.85f;
            i.Icon = ItemIcons.Create(i.S.Id, root, new Vector3(0f, size * 0.5f + 0.1f, 0f), size);
            if (i.Icon != null)
            {
                // 악세서리 받침은 아이콘 바탕판과 같은 색 (무기 보라 · 방탄복 파랑 · 가방 갈색)
                if (cat == NetConst.CatAcc) col = new Color(0.55f, 0.42f, 0.84f);
                else if (cat == NetConst.CatAccVest) col = new Color(0.29f, 0.5f, 0.84f);
                else if (cat == NetConst.CatAccBag) col = new Color(0.72f, 0.5f, 0.29f);
            }
            else if (cat == NetConst.CatGun)
            {
                var s = CharacterView.GunSize(i.S.Id);
                Part(root, PrimitiveType.Cube, new Vector3(0f, 0.18f, 0f), s, new Color(0.2f, 0.22f, 0.25f));
                Part(root, PrimitiveType.Cube, new Vector3(0f, 0.18f + s.y * 0.5f, -s.z * 0.15f), new Vector3(s.x * 0.6f, 0.05f, s.z * 0.35f), col);
            }
            else if (cat == NetConst.CatVest) Part(root, PrimitiveType.Cube, new Vector3(0f, 0.2f, 0f), new Vector3(0.6f, 0.3f, 0.45f), col);
            else if (cat == NetConst.CatBag) Part(root, PrimitiveType.Cube, new Vector3(0f, 0.25f, 0f), new Vector3(0.5f, 0.45f, 0.35f), col);
            else if (cat == NetConst.CatHeal) Part(root, PrimitiveType.Capsule, new Vector3(0f, 0.16f, 0f), new Vector3(0.26f, 0.3f, 0.26f), col, Quaternion.Euler(90f, 0f, 0f));
            else if (cat == NetConst.CatThrow) Part(root, PrimitiveType.Sphere, new Vector3(0f, 0.18f, 0f), Vector3.one * 0.32f, col);
            else Part(root, PrimitiveType.Cube, new Vector3(0f, 0.18f, 0f), new Vector3(0.3f, 0.22f, 0.3f), col);
            Part(root, PrimitiveType.Cylinder, new Vector3(0f, 0.02f, 0f), new Vector3(0.9f, 0.015f, 0.9f), Color.Lerp(col, Color.white, 0.45f));
            return root;
        }

        static void Part(Transform root, PrimitiveType t, Vector3 pos, Vector3 scale, Color c, Quaternion? rot = null)
        {
            var go = GameObject.CreatePrimitive(t);
            Destroy(go.GetComponent<Collider>());
            RuntimeMaterials.Apply(go);
            go.transform.SetParent(root, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            if (rot.HasValue) go.transform.localRotation = rot.Value;
            var r = go.GetComponent<Renderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            if (s_mpb == null) s_mpb = new MaterialPropertyBlock();
            s_mpb.SetColor("_BaseColor", c);
            s_mpb.SetColor("_Color", c);
            r.SetPropertyBlock(s_mpb);
        }

        /// <summary>종류 색 (바닥·인벤토리 공용)</summary>
        public static Color ColorOf(byte id)
        {
            var d = GameSession.Item(id);
            if (d == null) return Color.gray;
            switch (d.Cat)
            {
                case NetConst.CatGun: return id > 110 ? new Color(0.35f, 0.65f, 1f) : id > 100 ? new Color(1f, 0.4f, 0.3f) : new Color(0.85f, 0.85f, 0.85f);
                case NetConst.CatThrow: return id == 8 ? new Color(0.65f, 0.65f, 0.68f) : new Color(0.35f, 0.55f, 0.25f);
                case NetConst.CatHeal: return d.Level == 2 ? new Color(0.95f, 0.75f, 0.85f) : d.Level == 3 ? new Color(1f, 0.55f, 0.4f) : new Color(0.45f, 0.75f, 0.95f);
                case NetConst.CatVest: return new Color(0.3f, 0.42f, 0.75f);
                case NetConst.CatBag: return new Color(0.6f, 0.42f, 0.22f);
                case NetConst.CatGear: return new Color(0.6f, 0.85f, 0.5f);
                default: return new Color(1f, 0.82f, 0.25f);      // 악세서리
            }
        }

        /// <summary>GameHUD.OnGUI: 가까운 것 이름표, F 대상은 설명까지</summary>
        public void DrawLabels(Camera cam)
        {
            if (cam == null || _gc == null || _gc.Local == null || _gc.LocalDead) return;
            var me = _gc.Local.Position;
            foreach (var i in _near)
            {
                bool target = i == Nearest && !TargetBlocked;
                if (!target && i.Display) continue;      // 연습장 전시품은 촘촘히 놓여 있어 가장 가까운 것만
                if (!target && (i.Pos - me).sqrMagnitude > LabelDistance * LabelDistance) continue;
                Vector3 sp = cam.WorldToScreenPoint(new Vector3(i.Pos.x, i.Y + (i.Icon != null ? 1.3f : 0.7f), i.Pos.y));
                if (sp.z < 0) continue;
                float x = sp.x, y = Screen.height - sp.y;
                string name = GameSession.ItemName(i.S.Id) + (i.S.Count > 1 ? $" x{i.S.Count}" : "");
                if (!target) { UiKit.ShadowLabel(new Rect(x - UiKit.Px(100), y - UiKit.Px(9), UiKit.Px(200), UiKit.Px(18)), name, UiKit.Sized(UiKit.LabelCenter, 12), new Color(1f, 1f, 1f, 0.85f)); continue; }
                string desc = GameSession.ItemDesc(i.S.Id);
                string acc = "";
                if (i.S.Acc != null) foreach (var a in i.S.Acc) if (a != 0) acc += (acc.Length > 0 ? " · " : "+ ") + GameSession.ItemName(a);
                float h = UiKit.Px(acc.Length > 0 ? 62 : 46);
                var r = new Rect(x - UiKit.Px(190), y - h - UiKit.Px(6), UiKit.Px(380), h);
                UiKit.Panel(r, 0.55f);
                UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(3), r.width, UiKit.Px(22)), $"<b>F</b> 줍기  {name}", UiKit.Sized(UiKit.LabelCenter, 16));
                UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(24), r.width, UiKit.Px(18)), desc, UiKit.Sized(UiKit.LabelCenter, 12), new Color(0.85f, 0.9f, 1f));
                if (acc.Length > 0) UiKit.ShadowLabel(new Rect(r.x, r.y + UiKit.Px(41), r.width, UiKit.Px(18)), acc, UiKit.Sized(UiKit.LabelCenter, 12), new Color(1f, 0.85f, 0.4f));
            }
        }
    }
}
