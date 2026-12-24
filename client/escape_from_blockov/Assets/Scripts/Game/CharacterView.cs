using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 캐릭터 공통 표시: 펭귄 모델(CharacterModel, 2026-12-13; 못 읽으면 Capsule 높이 2·반지름 0.5) + 들고 있는 총, 이름·HP(HUD가 그림), 사망 연출.
    /// v9: 빈사 = 엎드려 기어가는 자세(이동 방향으로 꿈틀), 사망 = 2초 동안 쓰러진 뒤 사라짐 (19.15, 19.16)
    /// 판정은 X-Z 평면 원(반지름 CharacterRadius). 게임 로직 좌표는 (x, z), y는 표시용.
    /// </summary>
    public class CharacterView : MonoBehaviour
    {
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");

        public uint PlayerId { get; private set; }
        public string DisplayName { get; set; } = "";
        public ushort Hp { get; set; }
        public ushort MaxHp { get; set; } = 300;
        public byte WeaponId { get; set; }
        /// <summary>수류탄을 들고 있다 (로컬 연출, 2026-12-11)</summary>
        public bool HoldGrenade { get; set; }
        /// <summary>v17 슬라이딩 (game-spec 30장): 배를 대고 조준(= 진행) 방향으로 미끄러지는 자세. 로컬은 LocalPlayerController, 원격은 이동 속도로 정한다</summary>
        public bool Sliding { get; set; }
        float _slideW;
        float _slidePuffAt;
        bool _slidePosed;
        /// <summary>슬라이딩 애니메이션을 이 시각까지 유지 (원격: 속도가 기준 근처에서 흔들려도 엎드렸다 일어났다 반복하지 않게)</summary>
        float _slideHoldUntil;
        public bool IsLocal { get; private set; }
        public bool IsDying { get; private set; }
        public float AimAngle { get; protected set; }    // 도, +X 기준 반시계
        public float LastDamageTime { get; private set; } = -10f;
        /// <summary>v8 진영 (0 L, 1 R). 몸 색 = 진영색, 파티원은 연두 (game-spec 18.10)</summary>
        public byte Team { get; private set; }
        public bool IsPartyMember { get; private set; }
        /// <summary>아군인가 (나 포함). 진영전 = 같은 진영, 생존전 = 나만 (서버 AlliedTeam과 같은 규칙, 스쿼드는 아직 없음)</summary>
        public bool IsAlly => IsLocal || (!GameSession.IsBR && Team == GameSession.MyTeam);
        /// <summary>v9 빈사 (SC_PLAYER_DOWN ~ 부활·사망). DownedHp는 서버 값 + 초당 DownedDecay 감소 예측</summary>
        public bool IsDowned { get; private set; }
        public float DownedHp { get; private set; }
        public float DownedDecay { get; set; } = 6f;
        float _downedHpAt;
        /// <summary>v9 부활 중 (다른 사람이 F로 살리는 중): 끝나는 서버 시각, 0 = 아님</summary>
        public double ReviveEndMs { get; set; }
        public uint ReviverId { get; set; }

        public Vector2 PosXZ => new Vector2(transform.position.x, transform.position.z);

        Transform _pivot;       // 몸 중심(높이 1). 구르기 회전은 이 축을 돌린다
        Transform _body;
        Transform _aim;
        float _rollStart = -10f;
        float _rollSeconds = GameSession.RollSeconds;
        float _rollAngle;       // 구르는 방향 (도, AimAngle과 같은 기준)
        bool _slideWant;
        /// <summary>구르기 진행 중</summary>
        bool Rolling { get { float t = Time.time - _rollStart; return t >= 0f && t <= _rollSeconds; } }
        /// <summary>구르기에서 몸이 구르는 방향을 보는 구간 (눈가루·캡슐 엎드림도 이 동안)</summary>
        bool RollSliding { get { float t = Time.time - _rollStart; return t >= 0f && t < _rollSeconds * GameSession.RollFaceEnd; } }
        /// <summary>엎드리기를 시작시키는 신호 (돌진의 앞 절반). 그 뒤로 꺼 두면 컨트롤러가 배가 닿는 순간(엎드리기 75%) 루프를 거치지 않고 일어나기로 넘어간다</summary>
        bool RollDive { get { float t = Time.time - _rollStart; return t >= 0f && t < _rollSeconds * GameSession.RollDashTime * 0.5f; } }
        /// <summary>엎드리기 → 일어나기로 넘어가는 지점 (PenguinAnimatorBuilder diveUp의 종료 시각)</summary>
        const float DiveUpExit = 0.75f;
        /// <summary>몸이 향하는 각도: 구르기 앞 2/3은 구르는 방향, 그 외는 조준 방향</summary>
        float BodyAngle => RollSliding ? _rollAngle : AimAngle;
        Renderer[] _renderers;
        MaterialPropertyBlock _mpb;
        Color _baseColor;
        float _dieStart;
        Vector3 _fallAxis = Vector3.right;
        Vector3 _lastPos;
        float _crawlPhase;
        int _shownWeapon = -1;
        float _gunLen = 0.9f;
        /// <summary>총(_aim)을 펭귄 손에 붙였나 (이번 프레임)</summary>
        bool _gunInHand;
        /// <summary>2026-12-13 펭귄 모델 (없으면 캡슐)</summary>
        CharacterModel _model;
        MaterialPropertyBlock _modelMpb;
        /// <summary>모델 몸에 섞는 진영색 비율 (텍스처를 살리고 진영만 알아보게)</summary>
        const float ModelTint = 0.4f;

        public void Init(uint id, string displayName, bool isLocal, float radius)
        {
            PlayerId = id;
            DisplayName = displayName;
            IsLocal = isLocal;
            name = (isLocal ? "Local_" : "Remote_") + id;

            _pivot = new GameObject("Pivot").transform;
            _pivot.SetParent(transform, false);
            _pivot.localPosition = new Vector3(0, 1f, 0);

            _model = CharacterModel.Create(_pivot);
            if (_model == null)
            {
                _body = GameObject.CreatePrimitive(PrimitiveType.Capsule).transform;
                _body.SetParent(_pivot, false);
                _body.localPosition = Vector3.zero;
                _body.localScale = new Vector3(radius * 2f, 1f, radius * 2f);   // capsule 기본 높이 2, 지름 1
                Destroy(_body.GetComponent<Collider>());
                RuntimeMaterials.Apply(_body.gameObject);
            }
            else _modelMpb = new MaterialPropertyBlock();

            _aim = GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
            _aim.SetParent(_pivot, false);
            _aim.localScale = new Vector3(0.18f, 0.18f, 0.9f);
            Destroy(_aim.GetComponent<Collider>());
            RuntimeMaterials.Apply(_aim.gameObject);

            _renderers = GetComponentsInChildren<Renderer>();
            _mpb = new MaterialPropertyBlock();
            _baseColor = isLocal ? new Color(0.25f, 0.6f, 1f) : new Color(0.95f, 0.35f, 0.3f);
            ApplyColor(_baseColor);
            SetAim(0);
        }

        public void SetTeam(byte team, bool partyMember)
        {
            Team = team;
            IsPartyMember = partyMember;
            var c = GameSession.TeamColor(team);     // v10 (20.9): 파티원도 진영색 (이름만 초록)
            if (!IsLocal && GameSession.IsBR) c = GameSession.ColorR;     // 생존전: 나 말고는 모두 적 (빨강)
            _baseColor = IsLocal ? Color.Lerp(c, Color.white, 0.25f) : c * 0.85f;
            _baseColor.a = 1f;
            if (!IsDying) ApplyColor(_baseColor);
        }

        /// <summary>v8 부활: 사망 연출을 되돌린다 (로컬 캐릭터는 오브젝트를 유지한다)</summary>
        public void Revive()
        {
            IsDying = false;
            IsDowned = false;
            ReviveEndMs = 0;
            ReviverId = 0;
            transform.localScale = Vector3.one;
            if (_pivot != null) { _pivot.localRotation = Quaternion.identity; _pivot.localPosition = new Vector3(0, 1f, 0); }
            _model?.SetDead(false);
            Hp = MaxHp;
            LastDamageTime = -10f;
            ApplyColor(_baseColor);
        }

        /// <summary>v9 빈사 시작 (hp = 빈사 체력)</summary>
        public void SetDowned(float hp, float decayPerSec)
        {
            IsDowned = true;
            DownedHp = hp;
            _downedHpAt = Time.time;
            if (decayPerSec > 0) DownedDecay = decayPerSec;
            Hp = 0;
        }

        /// <summary>빈사 체력 갱신 (SC_DAMAGE)</summary>
        public void SetDownedHp(float hp)
        {
            DownedHp = hp;
            _downedHpAt = Time.time;
            LastDamageTime = Time.time;
        }

        /// <summary>지금 예상 빈사 체력 (마지막 서버 값에서 초당 감소)</summary>
        public float DownedHpNow => IsDowned ? Mathf.Max(0f, DownedHp - DownedDecay * (Time.time - _downedHpAt)) : 0f;

        /// <summary>v9 부활 (아군이 살림): 일어선다</summary>
        public void StandUp(ushort hp)
        {
            IsDowned = false;
            ReviveEndMs = 0;
            ReviverId = 0;
            Hp = hp;
            if (_pivot != null) { _pivot.localRotation = Quaternion.identity; _pivot.localPosition = new Vector3(0, 1f, 0); }
        }

        public void SetAim(float angleDeg)
        {
            AimAngle = angleDeg;
            if (_aim == null) return;
            float rad = angleDeg * Mathf.Deg2Rad;
            var dir = new Vector3(Mathf.Cos(rad), 0, Mathf.Sin(rad));
            _aim.localPosition = new Vector3(0, 0.3f, 0) + dir * (0.3f + _gunLen * 0.5f);
            _aim.localRotation = Quaternion.LookRotation(dir, Vector3.up);
        }

        public void SetPosition(float x, float z)
        {
            transform.position = new Vector3(x, 0, z);
        }

        /// <summary>v14 생존전 낙하 높이 (연출만, 판정 없음, game-spec 26.2). 몸(피벗)만 올린다 → 카메라·이름표는 땅 위치 그대로</summary>
        public float AirLift
        {
            get => _airLift;
            set
            {
                if (Mathf.Abs(_airLift - value) < 0.001f) return;
                _airLift = value;
                if (_pivot != null && !IsDowned && !IsDying) _pivot.localPosition = new Vector3(0, 1f + value, 0);
                if (_chute != null) _chute.localPosition = new Vector3(0, value, 0);
            }
        }
        float _airLift;
        Transform _chute;
        /// <summary>v14 낙하산 (머리 위 넓은 판 + 줄)</summary>
        public void SetParachute(bool on)
        {
            if (on && _chute == null)
            {
                _chute = new GameObject("Parachute").transform;
                _chute.SetParent(transform, false);
                var mpb = new MaterialPropertyBlock();
                void Part(Vector3 pos, Vector3 scale, Color c)
                {
                    var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    Destroy(go.GetComponent<Collider>());
                    RuntimeMaterials.Apply(go);
                    mpb.SetColor("_BaseColor", c);
                    mpb.SetColor("_Color", c);
                    go.GetComponent<Renderer>().SetPropertyBlock(mpb);
                    go.transform.SetParent(_chute, false);
                    go.transform.localPosition = pos;
                    go.transform.localScale = scale;
                }
                Part(new Vector3(0, 4.2f, 0), new Vector3(3.6f, 0.25f, 2.2f), new Color(0.95f, 0.55f, 0.15f));
                Part(new Vector3(-1.1f, 3.1f, 0), new Vector3(0.05f, 2.0f, 0.05f), new Color(0.9f, 0.9f, 0.9f));
                Part(new Vector3(1.1f, 3.1f, 0), new Vector3(0.05f, 2.0f, 0.05f), new Color(0.9f, 0.9f, 0.9f));
            }
            if (_chute != null) { _chute.gameObject.SetActive(on); _chute.localPosition = new Vector3(0, _airLift, 0); }
        }

        /// <summary>점프 시작 (펭귄 Jump_Up 애니메이션)</summary>
        public void PlayJump() => _model?.Jump();

        /// <summary>v13 착지 먼지 (점프 후 땅·윗면에 닿을 때)</summary>
        public void PlayLand() => DustPuff.Spawn(transform.position, 0.9f);

        /// <summary>v13 (game-spec 24장): 발 높이 y 포함 (낮은 구조물 위·점프)</summary>
        public void SetPosition(float x, float z, float y)
        {
            transform.position = new Vector3(x, y, z);
        }

        /// <summary>구르기 연출 (v19, game-spec 32.5): delay초 뒤부터 seconds 동안. 슬라이딩과 같은 동작을 단계 비율에 맞춰 재생한다: 돌진하며 엎드리기 → 미끄러지면서 일어나기 (UpdateSlide)</summary>
        public void PlayRoll(Vector2 dir, float delay = 0f, float seconds = GameSession.RollSeconds)
        {
            if (dir.sqrMagnitude < 1e-4f) return;
            _rollStart = Time.time + delay;
            _rollSeconds = Mathf.Max(0.05f, seconds);
            _rollAngle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
        }

        public void OnDamaged(ushort newHp)
        {
            Hp = newHp;
            LastDamageTime = Time.time;
            _model?.Hit();
        }

        public void PlayDeath()
        {
            if (IsDying) return;
            IsDying = true;
            IsDowned = false;
            _dieStart = Time.time;
            Hp = 0;
            _model?.SetDead(true);
            // 조준 반대쪽으로 넘어진다
            float rad = AimAngle * Mathf.Deg2Rad;
            var fwd = new Vector3(Mathf.Cos(rad), 0, Mathf.Sin(rad));
            _fallAxis = Vector3.Cross(Vector3.up, -fwd);
            if (_fallAxis.sqrMagnitude < 1e-4f) _fallAxis = Vector3.right;
        }

        /// <summary>총 상자 크기 (폭, 높이, 길이 m)</summary>
        public static Vector3 GunSize(byte weaponId)
        {
            switch (GameSession.WeaponClass(weaponId))     // v17: 무기군
            {
                case 2: return new Vector3(0.3f, 0.24f, 1.1f);      // 산탄총
                case 3: return new Vector3(0.14f, 0.14f, 1.7f);     // 저격총
                case 4: return new Vector3(0.3f, 0.28f, 1.35f);     // 기관총
                case 5: return new Vector3(0.16f, 0.16f, 1.3f);     // 소총
                case 6: return new Vector3(0.3f, 0.3f, 1.0f);       // 유탄발사기 (굵고 짧은 통)
                default: return new Vector3(0.18f, 0.18f, 0.9f);    // 권총
            }
        }

        bool _wasThrowing;
        /// <summary>
        /// 들고 있는 것이 바뀌면 교체 동작(CharacterModel: 내림 → 바꿈 → 올림, 0.4초). 가장 낮게 내렸을 때 모양을 바꾼다.
        /// 던지는 동안은 기다렸다가, 끝나면 새 총·다음 수류탄을 아래에서 들어 올린다
        /// </summary>
        void UpdateWeaponVisual()
        {
            if (_aim == null) return;
            int want = HoldGrenade ? 255 : WeaponId;
            if (_shownWeapon < 0 || _model == null || !_model.HasAnimation) { if (want != _shownWeapon) ShowWeapon(want); return; }
            if (_model.Throwing) { _wasThrowing = true; return; }
            if (_wasThrowing)
            {
                _wasThrowing = false;
                _model.SwapFromMiddle();
                if (want != _shownWeapon) ShowWeapon(want);
                return;
            }
            if (want == _shownWeapon) { _model.SwapRaise(); return; }
            _model.SwapLower();
            if (_model.SwapAtMiddle) { ShowWeapon(want); _model.SwapRaise(); }
        }

        /// <summary>교체 중에 쏘거나 던지면 바로 새 무기를 든다</summary>
        void FinishSwap()
        {
            int want = HoldGrenade ? 255 : WeaponId;
            if (_aim != null && want != _shownWeapon && _shownWeapon >= 0) { ShowWeapon(want); UpdateModelPose(); }
            _model?.EndSwap();
        }

        void ShowWeapon(int shown)
        {
            _shownWeapon = shown;
            Vector3 s = shown == 255 ? new Vector3(0.32f, 0.32f, 0.36f) : GunSize((byte)shown);     // 255 = 수류탄 (손에 든 둥근 것)
            _gunLen = s.z;
            _aimScale = s;
            _aim.localScale = s;
            SetAim(AimAngle);
        }

        ////////////////////////////////////////////////////////////////
        // v10 (game-spec 20장): 시야(안개)·총구 화염·기관총 회전 소리·민병대·발소리
        ////////////////////////////////////////////////////////////////
        /// <summary>시야 밖이면 false (FogOfWar가 매 프레임 정한다). 로컬은 항상 true</summary>
        public bool FogVisible { get; private set; } = true;
        public void SetFogVisible(bool v)
        {
            if (FogVisible == v || _renderers == null) return;
            FogVisible = v;
            foreach (var r in _renderers) if (r != null) r.enabled = v;
            if (_militiaFx != null) _militiaFx.gameObject.SetActive(v && MilitiaStart >= 0);
        }

        /// <summary>총구 끝 (월드). 손에 든 총이면 그 총의 앞 끝</summary>
        public Vector3 MuzzlePos
        {
            get
            {
                if (_gunInHand && _aim != null && !HoldGrenade) return _aim.position + _aim.forward * (_gunLen * 0.5f + 0.1f);
                float rad = AimAngle * Mathf.Deg2Rad;
                var dir = new Vector3(Mathf.Cos(rad), 0, Mathf.Sin(rad));
                return transform.position + new Vector3(0, 1.3f, 0) + dir * (0.3f + _gunLen + 0.1f);
            }
        }
        Transform _flash;
        float _flashUntil;
        public void MuzzleFlash()
        {
            if (_flash == null)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                go.name = "MuzzleFlash";
                Destroy(go.GetComponent<Collider>());
                RuntimeMaterials.Apply(go);
                var mpb = new MaterialPropertyBlock();
                var c = new Color(1f, 0.85f, 0.35f);
                mpb.SetColor(BaseColorId, c); mpb.SetColor(ColorId, c);
                mpb.SetColor("_EmissionColor", c * 3f);
                var rr = go.GetComponent<Renderer>();
                rr.SetPropertyBlock(mpb);
                rr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _flash = go.transform;
                _flash.SetParent(transform, true);
            }
            float rad = AimAngle * Mathf.Deg2Rad;
            _flash.position = MuzzlePos;
            _flash.rotation = Quaternion.LookRotation(new Vector3(Mathf.Cos(rad), 0, Mathf.Sin(rad)));
            float s = Random.Range(0.35f, 0.5f);
            _flash.localScale = new Vector3(s, s, s * 1.8f);
            _flash.gameObject.SetActive(true);
            _flashUntil = Time.time + 0.05f;
            if (_model != null)
            {
                float iv = GameSession.Weapons.TryGetValue(WeaponId, out var wd) ? wd.FireIntervalMs / 1000f : 0.2f;
                FinishSwap();
                _model.Fire(Mathf.Max(0.35f, iv * 1.3f + 0.2f), iv);
            }
            // 2026-12-11 (케로로팡팡): 기관총은 큰 별 모양 불꽃 + 탄피, 소총·권총은 탄피만
            var fwd = new Vector3(Mathf.Cos(rad), 0, Mathf.Sin(rad));
            var right = new Vector3(fwd.z, 0, -fwd.x);
            byte wc = GameSession.WeaponClass(WeaponId);
            if (wc == 4) MuzzleStar.Spawn(MuzzlePos + fwd * 0.25f, Random.Range(1.1f, 1.5f));
            if ((wc == 4 || wc == 5 || wc == 1) && FogVisible)
                ShellCasing.Spawn(transform.position + Vector3.up * 1.25f + fwd * 0.35f + right * 0.15f, right);
        }

        AudioSource _spinSrc;
        bool _spinning;
        float _spinStart;
        /// <summary>기관총 회전 소리: 켜면 예열 '위잉'(1초) → 회전 반복, 끄면 1초 동안 멈추는 소리</summary>
        public void SetSpinning(bool on)
        {
            if (_spinning == on) return;
            _spinning = on;
            if (_spinSrc == null) _spinSrc = SoundManager.MakeSource(gameObject);
            _spinSrc.Stop();
            _spinSrc.loop = false;
            _spinSrc.clip = SoundManager.GetClip(on ? SoundManager.SpinUp : SoundManager.SpinDown);
            _spinStart = Time.time;
            if (_spinSrc.clip != null) _spinSrc.Play();
        }
        void UpdateSpinSound()
        {
            if (_spinSrc == null) return;
            if (_spinning && !_spinSrc.loop && Time.time - _spinStart >= 0.98f)
            {
                _spinSrc.clip = SoundManager.GetClip(SoundManager.SpinLoop);
                _spinSrc.loop = true;
                if (_spinSrc.clip != null) _spinSrc.Play();
            }
            float v = IsLocal ? SoundManager.MasterVolume : SoundManager.VolumeAt(PosXZ, out float pan);
            _spinSrc.volume = v * 0.7f;
            if (!IsLocal) { SoundManager.VolumeAt(PosXZ, out float p2); _spinSrc.panStereo = p2; }
        }

        /// <summary>민병대 시작 (Time.time, 음수 = 없음). 발밑에 도는 고리</summary>
        public float MilitiaStart { get; set; } = -100f;
        Transform _militiaFx;
        Transform[] _militiaOrbs;
        void UpdateMilitia()
        {
            float k = MilitiaStart >= 0 ? 1f - (Time.time - MilitiaStart) / GameSession.MilitiaSeconds : 0f;
            if (k <= 0f || IsDying || IsDowned)
            {
                if (_militiaFx != null) _militiaFx.gameObject.SetActive(false);
                return;
            }
            if (_militiaFx == null)
            {
                _militiaFx = new GameObject("Militia").transform;
                _militiaFx.SetParent(transform, false);
                var disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                Destroy(disc.GetComponent<Collider>());
                RuntimeMaterials.Apply(disc);
                disc.transform.SetParent(_militiaFx, false);
                disc.transform.localScale = new Vector3(1.6f, 0.01f, 1.6f);
                disc.transform.localPosition = new Vector3(0, 0.02f, 0);
                var mpb = new MaterialPropertyBlock();
                var c = new Color(0.45f, 0.85f, 1f);
                mpb.SetColor(BaseColorId, c); mpb.SetColor(ColorId, c); mpb.SetColor("_EmissionColor", c * 1.5f);
                disc.GetComponent<Renderer>().SetPropertyBlock(mpb);
                disc.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _militiaOrbs = new Transform[3];
                for (int i = 0; i < 3; i++)
                {
                    var o = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    Destroy(o.GetComponent<Collider>());
                    RuntimeMaterials.Apply(o);
                    o.GetComponent<Renderer>().SetPropertyBlock(mpb);
                    o.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    o.transform.SetParent(_militiaFx, false);
                    o.transform.localScale = new Vector3(0.18f, 0.06f, 0.4f);
                    _militiaOrbs[i] = o.transform;
                }
            }
            _militiaFx.gameObject.SetActive(FogVisible);
            float s = 0.6f + 0.4f * k;
            _militiaFx.GetChild(0).localScale = new Vector3(1.6f * s, 0.01f, 1.6f * s);
            float spin = Time.time * 360f;
            for (int i = 0; i < 3; i++)
            {
                float a = (spin + i * 120f) * Mathf.Deg2Rad;
                _militiaOrbs[i].localPosition = new Vector3(Mathf.Cos(a) * 0.95f * s, 0.06f, Mathf.Sin(a) * 0.95f * s);
                _militiaOrbs[i].localRotation = Quaternion.Euler(0, -spin - i * 120f, 0);
            }
        }

        // 발소리: 걷는 원격 캐릭터 (시야 밖이어도 들린다). 한 프레임에 몇 개만
        float _nextStep;
        static int s_stepFrame, s_stepCount;
        Vector3 _stepLastPos;
        /// <summary>화면에서 움직이는 속도 (m/s, 부드럽게) — 슬라이딩 눈보라 크기</summary>
        float _moveSpeed;
        void UpdateFootsteps()
        {
            var pos = transform.position;
            float dt = Time.deltaTime;
            float speed = dt > 0 ? (pos - _stepLastPos).magnitude / dt : 0f;
            _stepLastPos = pos;
            if (speed < 40f) _moveSpeed = Mathf.Lerp(_moveSpeed, speed, 1f - Mathf.Exp(-10f * dt));
            if (IsLocal || IsDying || IsDowned || speed < 1.5f || Time.time < _nextStep) return;
            _nextStep = Time.time + 0.36f;
            if (s_stepFrame != Time.frameCount) { s_stepFrame = Time.frameCount; s_stepCount = 0; }
            if (++s_stepCount > 2) return;
            SoundManager.PlayAt(SoundManager.Step, PosXZ, 0.35f);
        }

        protected virtual void LateUpdate()
        {
            if (_renderers == null) return;
            UpdateWeaponVisual();
            if (_flash != null && _flash.gameObject.activeSelf && Time.time >= _flashUntil) _flash.gameObject.SetActive(false);
            UpdateSpinSound();
            UpdateMilitia();
            UpdateFootsteps();
            if (IsDying)
            {
                // 2초 쓰러짐 (19.16): 0.35초 동안 넘어짐 → 누운 채 → 마지막 0.4초 동안 가라앉으며 사라짐
                float el = Time.time - _dieStart;
                float fall = Mathf.Clamp01(el / 0.35f);
                if (_pivot != null)
                {
                    if (_model != null && _model.HasAnimation)
                    {
                        _pivot.localRotation = Quaternion.identity;     // 쓰러짐은 Death 애니메이션이 한다
                        _pivot.localPosition = new Vector3(0, 1f, 0);
                    }
                    else
                    {
                        _pivot.localRotation = Quaternion.AngleAxis(88f * (1f - (1f - fall) * (1f - fall)), _fallAxis);
                        _pivot.localPosition = new Vector3(0, Mathf.Lerp(1f, 0.5f, fall), 0);
                    }
                }
                float sink = Mathf.Clamp01((el - (GameSession.DeathFallSeconds - 0.4f)) / 0.4f);
                transform.localScale = Vector3.one * Mathf.Max(0.01f, 1f - sink);
                ApplyColor(Color.Lerp(_baseColor * 0.55f, Color.gray, sink));
                UpdateGunInHand();
                if (el >= GameSession.DeathFallSeconds && !IsLocal) Destroy(gameObject);
                return;
            }
            if (IsDowned) UpdateCrawl();
            else { if (_pivot != null) _pivot.localRotation = Quaternion.identity; UpdateSlide(); UpdateSlideLean(); }
            UpdateModelPose();
            UpdateGunInHand();
            float flash = Mathf.Clamp01(1f - (Time.time - LastDamageTime) / 0.15f);
            var bc = IsDowned ? Color.Lerp(_baseColor, new Color(0.35f, 0.35f, 0.35f), 0.45f) : _baseColor;
            ApplyColor(Color.Lerp(bc, Color.white, flash), flash);
        }

        // v17 슬라이딩 · v19 구르기. 펭귄 애니메이션이 있으면 몸짓은 Animator가 한다(철퍼덕 엎드리기 → 슬라이드 루프 → 일어나기,
        // PenguinAnimatorBuilder). 여기서는 상태·빠르기를 넘기고 눈가루만 뿌린다.
        // 캡슐(모델 없음)이면 0.15초에 걸쳐 앞으로 엎드리고(80°) 몸을 낮춘다. 구르는 중에는 구르기 단계가 우선
        void UpdateSlide()
        {
            if (_pivot == null) return;
            bool rolling = Rolling;
            bool want = rolling ? RollSliding : Sliding;
            if (_model != null)
            {
                if (rolling)
                {
                    // 일어나기는 배가 닿은 순간부터 구르기가 끝날 때까지
                    float dive = _rollSeconds * GameSession.RollDashTime;
                    _model.SetSlideTiming(dive, _rollSeconds - dive * DiveUpExit);
                }
                else if (want && !_slideWant) _model.SetSlideTiming(0f, 0f);
            }
            _slideWant = want;
            _slideW = Mathf.MoveTowards(_slideW, want ? 1f : 0f, Time.deltaTime / 0.15f);
            if (rolling) _slideHoldUntil = 0f;      // 구르기는 정해진 때에 바로 일어난다
            else if (want) _slideHoldUntil = Time.time + (IsLocal ? 0f : 0.2f);
            _model?.SetSliding(rolling ? RollDive : want || Time.time < _slideHoldUntil);
            if (want) SlidePuff();
            if (_model != null && _model.HasAnimation)
            {
                if (_slidePosed) { _slidePosed = false; _pivot.localPosition = new Vector3(0, 1f + _airLift, 0); }
                return;
            }
            if (_slideW <= 0f)
            {
                if (_slidePosed) { _slidePosed = false; _pivot.localPosition = new Vector3(0, 1f + _airLift, 0); }
                return;
            }
            _slidePosed = true;
            float rad = BodyAngle * Mathf.Deg2Rad;
            var axis = Vector3.Cross(Vector3.up, new Vector3(Mathf.Cos(rad), 0, Mathf.Sin(rad)));
            _pivot.localRotation = Quaternion.AngleAxis(80f * _slideW, axis);
            _pivot.localPosition = new Vector3(0, Mathf.Lerp(1f, 0.45f, _slideW) + _airLift, 0);
        }

        // v17 슬라이딩 기울기 (2026-12-17): 좌우로 돌 때 도는 쪽으로 살짝 기운다 (썰매처럼).
        // 진행(조준) 방향이 도는 빠르기 × 0.21, 최대 25° (A/D 최대 회전 120°/초 ≈ 25°). 로컬·원격 같은 식 (원격은 보간된 조준 방향)
        const float SlideLeanPerDegPerSec = 0.21f, SlideLeanMax = 25f;
        float _slideLean, _leanPrevAim;
        void UpdateSlideLean()
        {
            if (_pivot == null) return;
            float dt = Time.deltaTime;
            float rate = dt > 1e-4f ? Mathf.DeltaAngle(_leanPrevAim, AimAngle) / dt : 0f;
            _leanPrevAim = AimAngle;
            bool rolling = Rolling;
            // 조준 각도는 위에서 봐서 반시계(+)라 오른쪽으로 돌면 음수 → 앞 방향 축으로 음수만큼 돌리면 오른쪽으로 기운다
            float target = Sliding && !rolling ? Mathf.Clamp(rate * SlideLeanPerDegPerSec, -SlideLeanMax, SlideLeanMax) : 0f;
            _slideLean = Mathf.Lerp(_slideLean, target, 1f - Mathf.Exp(-10f * dt));
            if (rolling || Mathf.Abs(_slideLean) < 0.05f) return;
            float rad = AimAngle * Mathf.Deg2Rad;
            _pivot.localRotation = Quaternion.AngleAxis(_slideLean, new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad))) * _pivot.localRotation;
        }

        // 슬라이딩 눈가루: 땅에 닿아 있을 때. v19: 빠를수록 자주·크게, 최대 속도 근처에서는 몸 양옆으로도 튄다 (원격은 0.12초마다 하나)
        static readonly Color SnowColor = new Color(0.97f, 0.98f, 1f);
        void SlidePuff()
        {
            if (!FogVisible || Time.time < _slidePuffAt) return;
            if (transform.position.y > ObstacleMap.FloorAt(Mathf.FloorToInt(transform.position.x), Mathf.FloorToInt(transform.position.z)) + 0.05f) return;
            float k = Mathf.InverseLerp(GameSession.MoveSpeed, GameSession.MoveSpeed * GameSession.SprintMultiplier, _moveSpeed);
            float rad = BodyAngle * Mathf.Deg2Rad;
            var fwd = new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad));
            var side = new Vector3(fwd.z, 0f, -fwd.x);
            DustPuff.Spawn(transform.position - fwd * 0.7f, Mathf.Lerp(0.7f, 1.3f, k), SnowColor);
            if (IsLocal && k > 0.35f)
            {
                // 도는 쪽 바깥으로 더 튄다 (_slideLean: 오른쪽으로 돌면 −)
                float s = Mathf.Abs(_slideLean) > 6f ? Mathf.Sign(_slideLean) : (Random.value < 0.5f ? -1f : 1f);
                DustPuff.Spawn(transform.position + side * (0.65f * s) - fwd * 0.2f, Mathf.Lerp(0.4f, 0.9f, k), SnowColor, side * (s * 2.5f * k));
            }
            _slidePuffAt = Time.time + (IsLocal ? Mathf.Lerp(0.12f, 0.05f, k) : 0.12f);
        }

        // 빈사: 엎드린 자세 (몸을 이동·조준 방향으로 눕히고, 움직이면 좌우로 꿈틀)
        void UpdateCrawl()
        {
            if (_pivot == null) return;
            var pos = transform.position;
            var mv = pos - _lastPos;
            _lastPos = pos;
            float speed = Time.deltaTime > 0 ? mv.magnitude / Time.deltaTime : 0f;
            if (speed > 0.2f) _crawlPhase += Time.deltaTime * 9f;
            float rad = AimAngle * Mathf.Deg2Rad;
            var fwd = new Vector3(Mathf.Cos(rad), 0, Mathf.Sin(rad));
            var axis = Vector3.Cross(Vector3.up, fwd);
            float wiggle = speed > 0.2f ? Mathf.Sin(_crawlPhase) * 12f : 0f;
            _pivot.localRotation = Quaternion.AngleAxis(wiggle, Vector3.up) * Quaternion.AngleAxis(80f, axis);
            _pivot.localPosition = new Vector3(0, 0.45f + Mathf.Abs(Mathf.Sin(_crawlPhase)) * 0.05f, 0);
        }

        void ApplyColor(Color c, float flash = 0f)
        {
            if (_mpb == null) _mpb = new MaterialPropertyBlock();     // 플레이 중 스크립트 재컴파일 뒤에도 (직렬화되지 않는 필드)
            _mpb.SetColor(BaseColorId, c);
            _mpb.SetColor(ColorId, c);
            var body = _model != null ? _model.Body : null;
            foreach (var r in _renderers)
                if (r != null && r != body) r.SetPropertyBlock(_mpb);
            if (body != null)
            {
                if (_modelMpb == null) _modelMpb = new MaterialPropertyBlock();
                // 텍스처 몸: 진영색을 살짝 섞고, 맞으면 밝게 번쩍
                var mc = Color.Lerp(Color.white, c, ModelTint) * (1f + flash * 1.5f);
                mc.a = 1f;
                _modelMpb.SetColor(BaseColorId, mc);
                _modelMpb.SetColor(ColorId, mc);
                body.SetPropertyBlock(_modelMpb);
            }
        }

        /// <summary>
        /// 총을 펭귄 손에 붙인다 (애니메이션이 끝난 뒤 매 프레임): 손잡이 = 오른손.
        /// 총열 방향 = 숄더뷰·사격·걷기면 조준 방향(정면), 아니면 앞 아래(CharacterModel.LowPitch). 수류탄은 오른손에 쥔다.
        /// </summary>
        bool _poseSet;
        Vector3 _aimScale = Vector3.one;
        /// <summary>투척 준비 (버튼을 누르는 동안 팔을 뒤로 젖히고 기다림)</summary>
        public bool ThrowReady { set => _model?.SetThrowReady(value); }
        /// <summary>수류탄·연막탄을 던졌다 (내 것은 버튼을 뗀 때, 다른 사람 것은 SC_LOB)</summary>
        public void PlayThrow() { FinishSwap(); _model?.Throw(); }

        /// <summary>
        /// 무기 → 펭귄 자세 묶음 (2026-12-23): 권총 1 → 권총, 유탄발사기 6 → 유탄발사기, 기관총 4 → 기관총,
        /// 소총 5·저격총 3·샷건 2 → 소총. 수류탄·연막탄을 든 동안은 한 손이라 권총 자세
        /// </summary>
        public static int WeaponPoseOf(bool holdThrowable, byte weaponId)
        {
            if (holdThrowable) return CharacterModel.PosePistol;
            switch (GameSession.WeaponClass(weaponId))
            {
                case 1: return CharacterModel.PosePistol;
                case 4: return CharacterModel.PoseMG;
                case 6: return CharacterModel.PoseLauncher;
                default: return CharacterModel.PoseRifle;
            }
        }

        void UpdateGunInHand()
        {
            _gunInHand = false;
            if (_model == null || _aim == null || _model.RightHand == null) return;
            var r = _model.RightHand.position;
            // 교체 중: 총을 내리면서 짧아졌다가 새 총이 길어지며 올라온다
            float stow = _model.SwapWeight, len = Mathf.Lerp(1f, CharacterModel.StowScale, stow);
            _aim.localScale = _model.HandEmpty ? Vector3.zero : new Vector3(_aimScale.x, _aimScale.y, _aimScale.z * len);      // 손을 떠난 수류탄·(원격) 들고 있던 총은 던지기가 끝날 때까지 숨긴다
            if (_shownWeapon == 255) { _aim.position = r; _gunInHand = true; return; }
            float rad = AimAngle * Mathf.Deg2Rad;
            var aimDir = new Vector3(Mathf.Cos(rad), 0, Mathf.Sin(rad));
            // 평소엔 총구를 앞 아래로(LowPitch), 조준·걷기·사격 중엔 조준 방향. 두 날개가 이 총에 닿도록 클립을 구웠다 (PenguinAnimatorBuilder)
            float lowRad = CharacterModel.LowPitch[_model.WeaponPose] * Mathf.Deg2Rad;
            var low = aimDir * Mathf.Cos(lowRad) + Vector3.down * Mathf.Sin(lowRad);
            Vector3 dir = Vector3.Slerp(low, aimDir, _model.GunForwardWeight);
            if (stow > 0.001f)
            {
                float sr = CharacterModel.StowPitch * Mathf.Deg2Rad;
                dir = Vector3.Slerp(dir, aimDir * Mathf.Cos(sr) + Vector3.down * Mathf.Sin(sr), stow);
            }
            // v17 슬라이딩: 날개를 뒤로 뻗으니 총도 몸 옆에 뒤로 눕혀 든다
            float sw = _model.SlideWeight;
            if (sw > 0.001f)
            {
                float br = BodyAngle * Mathf.Deg2Rad;
                dir = Vector3.Slerp(dir, -new Vector3(Mathf.Cos(br), 0, Mathf.Sin(br)), sw);
            }
            var up = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.98f ? _pivot.forward : Vector3.up;
            _aim.SetPositionAndRotation(r + dir * (_gunLen * len * CharacterModel.GunHold), Quaternion.LookRotation(dir, up));
            _gunInHand = true;
        }

        /// <summary>펭귄 몸을 조준 방향으로 돌리고 애니메이션 파라미터를 넣는다 (뼈 자세는 애니메이션이 맡음)</summary>
        void UpdateModelPose()
        {
            if (_model == null) return;
            int pose = _shownWeapon < 0 ? WeaponPoseOf(HoldGrenade, WeaponId) : WeaponPoseOf(_shownWeapon == 255, (byte)_shownWeapon);     // 화면에 보이는 무기 기준
            if (pose != _model.WeaponPose || !_poseSet) { _model.SetWeaponPose(pose, !_poseSet); _poseSet = true; }
            float rad = BodyAngle * Mathf.Deg2Rad;
            // 조준 자세 = 숄더뷰. 원격은 시점을 모르니 총 내림 (쏘는 동안만 사격 자세)
            bool aiming = IsLocal && CameraRig.Shoulder;
            // 구르기: 뒤로 굴러도 돌진 단계가 끝나기 전에 구르는 방향을 보고, 마지막 1/3 동안 조준 방향으로 돌아온다
            float turn = Rolling ? Mathf.Max(1080f, 270f / (_rollSeconds * GameSession.RollDashTime)) : 1080f;
            _model.Face(new Vector3(Mathf.Cos(rad), 0, Mathf.Sin(rad)), !IsDowned && !IsDying && _slideW < 0.5f, aiming && !Sliding && !Rolling, turn);
        }
    }
}
