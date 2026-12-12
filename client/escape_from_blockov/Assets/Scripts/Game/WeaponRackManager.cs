using System.Collections.Generic;
using Blockov.Net;
using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v10 본진 무기 진열대 (game-spec 20.3, 테스트용 — 나중에 상점으로 대체).
    /// 우리 본진의 부활 거점마다 특수 무기 전 종류를 한 줄로 늘어놓는다. 2.5m 안에서 F → CS_TAKE_RACK (무한, 슬롯 1 교체, 바로 장착)
    /// </summary>
    public sealed class WeaponRackManager : MonoBehaviour
    {
        struct Item { public Vector2 Pos; public byte WeaponId; public Transform Gun; }
        readonly List<Item> _items = new List<Item>();
        readonly List<GameObject> _objs = new List<GameObject>();
        GameController _gc;
        bool _built;
        int _near = -1;
        float _lastTake = -10f;

        void Start() => _gc = GetComponent<GameController>();

        void Build()
        {
            _built = true;
            var ids = new List<byte>();
            foreach (var kv in GameSession.Weapons) if (kv.Value.Slot == GameSession.SlotSpecial) ids.Add(kv.Key);
            ids.Sort();
            // v16 (29.6): 연막탄·방탄복3·가방3도 진열 (서버 CS_TAKE_RACK이 아이템 id를 받는다)
            foreach (byte gid in new byte[] { 8, 32, 42 }) if (GameSession.Item(gid) != null && (gid != 8 || GameSession.Weapons.ContainsKey(gid))) ids.Add(gid);
            if (ids.Count == 0) return;
            int basePoint = WarSession.BasePoint(GameSession.MyTeam);
            var mpbTable = new MaterialPropertyBlock();
            var tc = new Color(0.35f, 0.27f, 0.2f);
            mpbTable.SetColor("_BaseColor", tc); mpbTable.SetColor("_Color", tc);
            var mpbGun = new MaterialPropertyBlock();
            var gc = new Color(0.2f, 0.22f, 0.25f);
            mpbGun.SetColor("_BaseColor", gc); mpbGun.SetColor("_Color", gc);
            foreach (var sp in WarSession.SpawnPoints)
            {
                if (sp.Region != basePoint) continue;
                float w = ids.Count * 1.6f;
                var table = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Destroy(table.GetComponent<Collider>());
                RuntimeMaterials.Apply(table);
                table.GetComponent<Renderer>().SetPropertyBlock(mpbTable);
                table.name = "WeaponRack";
                table.transform.position = new Vector3(sp.Pos.x, 0.35f, sp.Pos.y);
                table.transform.localScale = new Vector3(w, 0.7f, 0.9f);
                _objs.Add(table);
                for (int i = 0; i < ids.Count; i++)
                {
                    var p = new Vector2(sp.Pos.x + (i - (ids.Count - 1) * 0.5f) * 1.6f, sp.Pos.y);
                    var gun = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    Destroy(gun.GetComponent<Collider>());
                    RuntimeMaterials.Apply(gun);
                    gun.GetComponent<Renderer>().SetPropertyBlock(mpbGun);
                    gun.transform.position = new Vector3(p.x, 1.05f, p.y);
                    gun.transform.localScale = GunScale(ids[i]);
                    _objs.Add(gun);
                    _items.Add(new Item { Pos = p, WeaponId = ids[i], Gun = gun.transform });
                }
            }
        }

        static Vector3 GunScale(byte id)
        {
            switch (id)
            {
                case 2: return new Vector3(0.3f, 0.24f, 1.1f);
                case 3: return new Vector3(0.14f, 0.14f, 1.7f);
                case 4: return new Vector3(0.3f, 0.28f, 1.35f);
                case 5: return new Vector3(0.16f, 0.16f, 1.3f);
                default: return new Vector3(0.18f, 0.18f, 0.9f);
            }
        }

        void OnDestroy() { foreach (var o in _objs) if (o != null) Destroy(o); }

        void Update()
        {
            if (!_built && WarSession.SpawnPoints.Count > 0 && GameSession.Weapons.Count > 0) Build();
            float spin = Time.time * 40f;
            foreach (var it in _items) if (it.Gun != null) it.Gun.rotation = Quaternion.Euler(0, spin, 0);
            _near = -1;
            if (_gc == null || _gc.LocalView == null || _gc.LocalDead || _gc.LocalDowned) return;
            var me = _gc.LocalView.PosXZ;
            float best = GameSession.RackRange * GameSession.RackRange;
            for (int i = 0; i < _items.Count; i++)
            {
                float d = (_items[i].Pos - me).sqrMagnitude;
                if (d <= best) { best = d; _near = i; }
            }
            if (_near < 0) return;
            bool press = false;
#if ENABLE_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            press = kb != null && kb.fKey.wasPressedThisFrame;
#endif
            if (press && Time.time - _lastTake > 0.3f)
            {
                _lastTake = Time.time;
                byte id = _items[_near].WeaponId;
                // 같은 무기면 탄창·붕대만 채운다 (서버와 같은 규칙). 다른 무기면 하던 붕대·재장전이 취소된다
                if (GameSession.SpecialWeaponId == id && GameSession.Weapons.TryGetValue(id, out var wd)) GameSession.Ammo[0] = wd.MagazineSize;
                else { if (_gc.Local != null) { _gc.Local.CancelBandagePublic(); _gc.Local.StopSpin(); } GameSession.Reloading = false; }
                NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_TAKE_RACK).WriteByte(_items[_near].WeaponId));
                SoundManager.Play(SoundManager.Rack, 0.8f);
            }
        }

        void OnGUI()
        {
            if (_gc == null || _items.Count == 0) return;
            var cam = _gc.Rig != null ? _gc.Rig.GetComponent<Camera>() : Camera.main;
            if (cam == null) return;
            UiKit.Begin();
            var small = UiKit.Sized(UiKit.LabelCenter, 12);
            var me = _gc.LocalView != null ? _gc.LocalView.PosXZ : Vector2.zero;
            for (int i = 0; i < _items.Count; i++)
            {
                if ((_items[i].Pos - me).sqrMagnitude > 18f * 18f) continue;
                Vector3 sp = cam.WorldToScreenPoint(new Vector3(_items[i].Pos.x, 1.6f, _items[i].Pos.y));
                if (sp.z < 0) continue;
                float x = sp.x, y = Screen.height - sp.y;
                bool near = i == _near;
                UiKit.ShadowLabel(new Rect(x - 60, y - UiKit.Px(18), 120, UiKit.Px(18)), GameSession.ItemName(_items[i].WeaponId), small,
                    near ? new Color(1f, 0.9f, 0.4f) : new Color(1, 1, 1, 0.7f));
                if (near)
                {
                    string t = GameSession.SpecialWeaponId == _items[i].WeaponId ? "<b>F</b> 보급 (탄·붕대)" : "<b>F</b> 들기 (+붕대 보급)";
                    UiKit.ShadowLabel(new Rect(x - 80, y + UiKit.Px(2), 160, UiKit.Px(22)), t, UiKit.Sized(UiKit.LabelCenter, 15));
                }
            }
        }
    }
}
