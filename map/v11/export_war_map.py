#!/usr/bin/env python3
"""v11 거점 연결표(out/points.json) → 서버·클라 코드 생성.

  server/GameServer/WarMapData.h                         (CP949 + CRLF, GameServer·DummyClient 공용)
  client/escape_from_blockov/Assets/Scripts/Map/WarMapData.cs   (UTF-8 + LF)

bake_map.py가 굽기 끝에 부른다. 따로 실행: python export_war_map.py [out_dir]
영토 단위 = 거점. 위치 → 거점은 가장 가까운 거점(보로노이). 진영: A = L(0, 왼쪽), B = R(1), neutral = 2.
"""
import json, os, sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", ".."))
SERVER_OUT = os.path.join(ROOT, "server", "GameServer", "WarMapData.h")
CLIENT_OUT = os.path.join(ROOT, "client", "escape_from_blockov", "Assets", "Scripts", "Map", "WarMapData.cs")
OWNER = {"A": 0, "B": 1, "neutral": 2}
MAX_ADJ = 4


def load(out_dir):
    pts = json.load(open(os.path.join(out_dir, "points.json"), encoding="utf-8"))
    objs = json.load(open(os.path.join(out_dir, "objects.json"), encoding="utf-8"))
    ids = [p["id"] for p in pts]
    if len(pts) > 56:
        raise SystemExit("거점은 56개까지 (SC_TERRITORY Owner[13] 비트)")
    for p in pts:
        if "adj" not in p:
            raise SystemExit("points.json에 adj가 없다: bake_map.py로 다시 구울 것")
        if len(p["adj"]) > MAX_ADJ:
            raise SystemExit("거점 %s: 인접은 %d개까지" % (p["id"], MAX_ADJ))
    bases = [i for i, p in enumerate(pts) if p.get("base")]
    if len(bases) != 2 or OWNER[pts[bases[0]]["owner"]] == OWNER[pts[bases[1]]["owner"]]:
        raise SystemExit("본진은 A·B 하나씩이어야 한다")
    base_of = [0, 0]
    for i in bases:
        base_of[OWNER[pts[i]["owner"]]] = i
    spawns = []
    for i, p in enumerate(pts):
        for s in p.get("spawns") or [[p["x"], p["z"]]]:
            spawns.append((i, float(s[0]), float(s[1])))
    return objs["width"], objs["height"], pts, ids, base_of, spawns


def gen_cpp(W, H, pts, ids, base_of, spawns):
    L = []
    L.append("#pragma once")
    L.append("////////////////////////////////////////////////////////////////////////")
    L.append("// v11 섬 맵 거점 연결표 - map/v11/export_war_map.py가 생성 (직접 고치지 말 것)")
    L.append("//  원본: map/v11/island_v11.json (points, point_links) → bake_map.py → out/points.json")
    L.append("//  영토 단위 = 거점 r (0..Count-1). 위치의 거점 = 가장 가까운 거점. 진영 0 = A(L), 1 = B(R), 2 = 중립")
    L.append("//  NetLib 의존 없음 (DummyClient도 사용)")
    L.append("////////////////////////////////////////////////////////////////////////")
    L.append("#include <cstdint>")
    L.append("")
    L.append("namespace WarMapData")
    L.append("{")
    L.append("\tconst int WorldW = %d, WorldH = %d;" % (W, H))
    L.append("\tconst int Count = %d;" % len(pts))
    L.append("\tconst int MaxAdj = %d;" % MAX_ADJ)
    L.append("\tconst int BaseL = %d, BaseR = %d;     // 본진 거점 (%s, %s)" % (base_of[0], base_of[1], ids[base_of[0]], ids[base_of[1]]))
    L.append("")
    L.append("\tstruct Point")
    L.append("\t{")
    L.append("\t\tconst char* id;")
    L.append("\t\tfloat x, z;")
    L.append("\t\tuint8_t startOwner;     // 0 L, 1 R, 2 중립")
    L.append("\t\tbool isBase;")
    L.append("\t\tint8_t adjCount;")
    L.append("\t\tint8_t adj[MaxAdj];")
    L.append("\t};")
    L.append("")
    L.append("\tconst Point Points[Count] =")
    L.append("\t{")
    for i, p in enumerate(pts):
        a = [ids.index(x) for x in p["adj"]]
        a_full = a + [-1] * (MAX_ADJ - len(a))
        L.append("\t\t{ \"%s\", %.1ff, %.1ff, %d, %s, %d, { %s } },      // %d" % (
            p["id"], p["x"], p["z"], OWNER[p["owner"]], "true" if p.get("base") else "false", len(a),
            ", ".join(str(v) for v in a_full), i))
    L.append("\t};")
    L.append("")
    L.append("\t// 부활 거점 (id 순서 = 서버·클라 부활 거점 번호). 본진은 여러 개, 나머지 거점은 1개")
    L.append("\tstruct Spawn { uint8_t point; float x, z; };")
    L.append("\tconst int SpawnCount = %d;" % len(spawns))
    L.append("\tconst Spawn Spawns[SpawnCount] =")
    L.append("\t{")
    for (i, x, z) in spawns:
        L.append("\t\t{ %d, %.1ff, %.1ff },     // %s" % (i, x, z, ids[i]))
    L.append("\t};")
    L.append("")
    L.append("\t// 위치 → 거점 (가장 가까운 거점, 같으면 번호가 작은 쪽)")
    L.append("\tinline int PointOfPos(float x, float z)")
    L.append("\t{")
    L.append("\t\tint best = 0;")
    L.append("\t\tfloat bd = 1e30f;")
    L.append("\t\tfor (int i = 0; i < Count; i++)")
    L.append("\t\t{")
    L.append("\t\t\tfloat dx = x - Points[i].x, dz = z - Points[i].z, d = dx * dx + dz * dz;")
    L.append("\t\t\tif (d < bd) { bd = d; best = i; }")
    L.append("\t\t}")
    L.append("\t\treturn best;")
    L.append("\t}")
    L.append("}")
    return "\r\n".join(L) + "\r\n"


def cs_str(s):
    return '"' + s.replace("\\", "\\\\").replace('"', '\\"') + '"'


def gen_cs(W, H, pts, ids, base_of, spawns):
    L = []
    L.append("// v11 섬 맵 거점 연결표 - map/v11/export_war_map.py가 생성 (직접 고치지 말 것)")
    L.append("//  원본: map/v11/island_v11.json (points, point_links) → bake_map.py → out/points.json")
    L.append("//  서버 server/GameServer/WarMapData.h와 같은 값. 영토 단위 = 거점, 위치의 거점 = 가장 가까운 거점")
    L.append("using UnityEngine;")
    L.append("")
    L.append("public static class WarMapData")
    L.append("{")
    L.append("    public const int WorldW = %d, WorldH = %d;" % (W, H))
    L.append("    public const int Count = %d;" % len(pts))
    L.append("    public const int BaseL = %d, BaseR = %d;" % (base_of[0], base_of[1]))
    L.append("")
    L.append("    public static readonly string[] Ids = { %s };" % ", ".join(cs_str(p["id"]) for p in pts))
    L.append("    public static readonly string[] Labels = { %s };" % ", ".join(cs_str(p["label"]) for p in pts))
    L.append("    public static readonly Vector2[] Pos =")
    L.append("    {")
    for p in pts:
        L.append("        new Vector2(%.1ff, %.1ff)," % (p["x"], p["z"]))
    L.append("    };")
    L.append("    public static readonly byte[] StartOwner = { %s };" % ", ".join(str(OWNER[p["owner"]]) for p in pts))
    L.append("    public static readonly bool[] IsBase = { %s };" % ", ".join("true" if p.get("base") else "false" for p in pts))
    L.append("    public static readonly int[][] Adj =")
    L.append("    {")
    for p in pts:
        L.append("        new[] { %s },     // %s" % (", ".join(str(ids.index(x)) for x in p["adj"]), p["id"]))
    L.append("    };")
    L.append("")
    L.append("    /// <summary>부활 거점 (번호 = 서버 부활 거점 id): 거점 번호, 위치</summary>")
    L.append("    public static readonly int[] SpawnPoint = { %s };" % ", ".join(str(s[0]) for s in spawns))
    L.append("    public static readonly Vector2[] SpawnPos =")
    L.append("    {")
    for (i, x, z) in spawns:
        L.append("        new Vector2(%.1ff, %.1ff),     // %s" % (x, z, ids[i]))
    L.append("    };")
    L.append("")
    L.append("    /// <summary>위치 → 거점 (가장 가까운 거점, 같으면 번호가 작은 쪽. 서버 PointOfPos와 같음)</summary>")
    L.append("    public static int PointOfPos(Vector2 p)")
    L.append("    {")
    L.append("        int best = 0;")
    L.append("        float bd = float.MaxValue;")
    L.append("        for (int i = 0; i < Count; i++)")
    L.append("        {")
    L.append("            float d = (p - Pos[i]).sqrMagnitude;")
    L.append("            if (d < bd) { bd = d; best = i; }")
    L.append("        }")
    L.append("        return best;")
    L.append("    }")
    L.append("}")
    return "\n".join(L) + "\n"


def export(out_dir):
    W, H, pts, ids, base_of, spawns = load(out_dir)
    cpp = gen_cpp(W, H, pts, ids, base_of, spawns)
    cs = gen_cs(W, H, pts, ids, base_of, spawns)
    os.makedirs(os.path.dirname(SERVER_OUT), exist_ok=True)
    with open(SERVER_OUT, "wb") as fp:
        fp.write(cpp.encode("cp949"))
    os.makedirs(os.path.dirname(CLIENT_OUT), exist_ok=True)
    with open(CLIENT_OUT, "wb") as fp:
        fp.write(cs.encode("utf-8"))
    print("war map: %d points, %d spawns -> %s, %s" % (len(pts), len(spawns),
          os.path.relpath(SERVER_OUT, ROOT), os.path.relpath(CLIENT_OUT, ROOT)))


if __name__ == "__main__":
    export(sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, "out"))
