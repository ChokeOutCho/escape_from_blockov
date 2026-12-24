# 바닥 아이템 아이콘 87종

`build_icons.py`가 `server/GameServer/items.txt`를 읽어 `Assets/Resources/Icons/item_icons.png`(2048², 204px 칸 10×10)와 `item_icons_map.txt`(아이템 id → 칸)를 만든다. PNG는 직접 고치지 말고 스크립트를 고쳐 다시 만든다.

- 실행: `pip install bpy opencv-python numpy resvg-py` → `python build_icons.py` (약 30초, `.meta`와 `M_ItemIcon.mat`은 건드리지 않는다). `python build_icons.py <출력> <낱장 폴더>`면 낱장 PNG도 만든다.
- 총 18종: `render_guns.py`가 `../weapons/build_weapons.py`의 모델을 그대로 그린다. 무기 모델을 고치면 아이콘도 다시 만들 것. 긴 총은 길이만 줄인다(`SQUASH`).
- 나머지: `draw_items.py`(SVG). 악세서리는 효과 번호(`FX_*`, items.txt v1)마다 그림 하나 — 새 효과를 넣으면 `_art`에 추가해야 한다(없으면 KeyError).
- 바탕판: 무기 악세서리 보라 육각 · 방탄복 파란 방패 · 가방 갈색 네모 · 보조장비 초록 원
- 분류 아이콘(악세서리 오른쪽 아래 흰 동그라미) = 끼우는 곳: 총알 세 발(아무 총) · 산탄총 · 저격총 · 기관총 · 유탄발사기 · 권총 · 소총 · 방탄복 · 가방 · 지느러미 · 발 · 부리 · 깃털. `draw_items.py`의 `tag_of`(효과 번호 → 분류)·`GUN_TAG`·`tag`. 그림이 가려지면 `PLACE`로 옮긴다
- 등급: 하 = 흰 테두리 1칸, 중 = 하늘 2칸, 상 = 금색 3칸. 등급 없음 = 흰 테두리만
- 게임에서는 `ItemIcons.cs`가 읽고 `GroundItemManager`가 바닥에 세운다. 표에 없는 id는 예전 상자 모양으로 나온다.
