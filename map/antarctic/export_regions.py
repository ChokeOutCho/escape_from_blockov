#!/usr/bin/env python3
"""남극 맵 지명 표(antarctic_v1.json regions·war) → 서버·클라 코드 생성.

  server/GameServer/WarMapData.h                                (CP949 + CRLF, GameServer·DummyClient 공용)
  client/escape_from_blockov/Assets/Scripts/Map/WarMapData.cs   (UTF-8 + LF)

bake_antarctic.py가 굽기 끝에 부른다. 코드 모양은 map/v11/export_war_map.py의 것을 그대로 쓴다.
생존전에서는 위치 표시(가장 가까운 지명)로, 진영전(보조 모드)에서는 거점으로 쓴다.
옛 서버 테스트(v11 맵)는 컴파일 옵션 BLOCKOV_MAP_V11로 WarMapDataV11.h를 쓴다.
"""
import importlib.util, json, os, sys

HERE = os.path.dirname(os.path.abspath(__file__))


def export(src):
    path = os.path.join(HERE, "..", "v11", "export_war_map.py")
    if not os.path.exists(path):
        print("지명 표: map/v11/export_war_map.py가 없어 건너뜀")
        return
    spec = importlib.util.spec_from_file_location("export_war_map", path)
    ew = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(ew)
    war, ids = src["war"], [r["id"] for r in src["regions"]]
    adj = {i: [] for i in ids}
    for a, b in war["links"]:
        adj[a].append(b)
        adj[b].append(a)
    over = [i for i in ids if len(adj[i]) > ew.MAX_ADJ]
    if over:
        raise SystemExit("이웃은 %d개까지: %s" % (ew.MAX_ADJ, over))
    pts, base = [], {war["base_l"]: "A", war["base_r"]: "B"}
    for r in src["regions"]:
        i = r["id"]
        owner = base.get(i) or ("A" if i in war["own_l"] else "B" if i in war["own_r"] else "neutral")
        pts.append({"id": i, "label": r["label"], "x": float(r["x"]), "z": float(r["z"]), "owner": owner, "base": i in base, "adj": adj[i]})
    spawns = [(n, float(x), float(z)) for n, i in enumerate(ids) for x, z in war["base_spawns"].get(i, [[pts[n]["x"], pts[n]["z"]]])]
    a = (src["meta"]["width"], src["meta"]["height"], pts, ids, [ids.index(war["base_l"]), ids.index(war["base_r"])], spawns)

    def note(t):
        return (t.replace("v11 섬 맵 거점 연결표 - map/v11/export_war_map.py", "남극 맵 지명 표 - map/antarctic/export_regions.py")
                 .replace("map/v11/island_v11.json (points, point_links) → bake_map.py → out/points.json", "map/antarctic/antarctic_v1.json (regions, war)"))
    cpp = note(ew.gen_cpp(*a)).replace("#pragma once\r\n", "#pragma once\r\n#ifdef BLOCKOV_MAP_V11\r\n#include \"WarMapDataV11.h\"      // 옛 v11 맵 (서버 기능 테스트 빌드 전용)\r\n#else\r\n", 1) + "#endif\r\n"
    server = os.path.join(ew.ROOT, "server", "GameServer", "WarMapData.h")
    if not os.path.isdir(os.path.dirname(server)):
        print("지명 표: 저장소 밖이라 건너뜀")
        return
    with open(server, "wb") as fp:
        fp.write(cpp.encode("cp949"))
    with open(os.path.join(ew.ROOT, "client", "escape_from_blockov", "Assets", "Scripts", "Map", "WarMapData.cs"), "wb") as fp:
        fp.write(note(ew.gen_cs(*a)).encode("utf-8"))
    print("지명 표: %d곳, 부활 자리 %d개" % (len(pts), len(spawns)))


if __name__ == "__main__":
    export(json.load(open(sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, "antarctic_v1.json"), encoding="utf-8")))
