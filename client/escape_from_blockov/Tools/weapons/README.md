# 무기 모델 18종

`build_weapons.py`가 `Assets/Weapons/Models/W_<무기군>_<계열>.fbx`와 팔레트 텍스처를 만든다. FBX·PNG는 직접 고치지 말고 스크립트를 고쳐 다시 만든다.

- 실행: `pip install bpy` → `python build_weapons.py` (`.meta`와 `M_Weapons.mat`은 건드리지 않는다)
- 무기군: Rifle · Sniper · Shotgun · MG · Pistol · Launcher
- 계열(우열 없음): Power 화력(진홍, 굵은 총열·큰 총구) · Rapid 속사(흰색·파랑, 드럼·긴 탄창·다총열) · Balanced 균형(올리브, 표준형)
- 원점 = 오른손 자리, +z = 총구, +y = 위, 단위 m. 오른손 뒤로는 약 0.135m까지만(더 길면 펭귄 가슴을 뚫는다).
- 자식: `Body`(메시), `Muzzle`(총구 끝), `GripL`(왼손 자리 = `PenguinAnimatorBuilder.WeaponPoses`의 `Fore`), `W_MG_Rapid`만 `Barrels`(z축으로 돌리는 총열)
- 머티리얼은 `M_Weapons` 하나. 색은 `PALETTE`, 계열 색 바꿔치기는 `THEME`, 굵기는 `FAT`.
