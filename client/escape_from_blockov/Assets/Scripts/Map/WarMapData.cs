// v11 섬 맵 거점 연결표 - map/v11/export_war_map.py가 생성 (직접 고치지 말 것)
//  원본: map/v11/island_v11.json (points, point_links) → bake_map.py → out/points.json
//  서버 server/GameServer/WarMapData.h와 같은 값. 영토 단위 = 거점, 위치의 거점 = 가장 가까운 거점
using UnityEngine;

public static class WarMapData
{
    public const int WorldW = 960, WorldH = 480;
    public const int Count = 13;
    public const int BaseL = 0, BaseR = 1;

    public static readonly string[] Ids = { "A", "B", "N1", "N3", "N2", "M1", "M3", "M2", "S1", "S5", "S2", "S4", "S3" };
    public static readonly string[] Labels = { "A 본진", "B 본진", "북1", "북3", "북2", "중1", "중3", "중2", "남1", "남5", "남2", "남4", "남3" };
    public static readonly Vector2[] Pos =
    {
        new Vector2(70.0f, 260.0f),
        new Vector2(890.0f, 260.0f),
        new Vector2(220.0f, 366.0f),
        new Vector2(740.0f, 366.0f),
        new Vector2(480.0f, 412.0f),
        new Vector2(265.0f, 260.0f),
        new Vector2(695.0f, 260.0f),
        new Vector2(480.0f, 266.0f),
        new Vector2(165.0f, 135.0f),
        new Vector2(795.0f, 135.0f),
        new Vector2(308.0f, 131.0f),
        new Vector2(652.0f, 131.0f),
        new Vector2(480.0f, 143.0f),
    };
    public static readonly byte[] StartOwner = { 0, 1, 0, 1, 2, 0, 1, 2, 0, 1, 0, 1, 2 };
    public static readonly bool[] IsBase = { true, true, false, false, false, false, false, false, false, false, false, false, false };
    public static readonly int[][] Adj =
    {
        new[] { 2, 5, 8 },     // A
        new[] { 3, 6, 9 },     // B
        new[] { 0, 4 },     // N1
        new[] { 1, 4 },     // N3
        new[] { 2, 3, 7 },     // N2
        new[] { 0, 7, 10 },     // M1
        new[] { 1, 7, 11 },     // M3
        new[] { 5, 6, 4 },     // M2
        new[] { 0, 10 },     // S1
        new[] { 1, 11 },     // S5
        new[] { 5, 8, 12 },     // S2
        new[] { 6, 9, 12 },     // S4
        new[] { 10, 11 },     // S3
    };

    /// <summary>부활 거점 (번호 = 서버 부활 거점 id): 거점 번호, 위치</summary>
    public static readonly int[] SpawnPoint = { 0, 0, 0, 1, 1, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };
    public static readonly Vector2[] SpawnPos =
    {
        new Vector2(84.0f, 260.0f),     // A
        new Vector2(84.0f, 240.0f),     // A
        new Vector2(84.0f, 282.0f),     // A
        new Vector2(876.0f, 260.0f),     // B
        new Vector2(876.0f, 240.0f),     // B
        new Vector2(876.0f, 282.0f),     // B
        new Vector2(220.0f, 366.0f),     // N1
        new Vector2(740.0f, 366.0f),     // N3
        new Vector2(480.0f, 412.0f),     // N2
        new Vector2(265.0f, 260.0f),     // M1
        new Vector2(695.0f, 260.0f),     // M3
        new Vector2(480.0f, 266.0f),     // M2
        new Vector2(165.0f, 135.0f),     // S1
        new Vector2(795.0f, 135.0f),     // S5
        new Vector2(308.0f, 131.0f),     // S2
        new Vector2(652.0f, 131.0f),     // S4
        new Vector2(480.0f, 143.0f),     // S3
    };

    /// <summary>위치 → 거점 (가장 가까운 거점, 같으면 번호가 작은 쪽. 서버 PointOfPos와 같음)</summary>
    public static int PointOfPos(Vector2 p)
    {
        int best = 0;
        float bd = float.MaxValue;
        for (int i = 0; i < Count; i++)
        {
            float d = (p - Pos[i]).sqrMagnitude;
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }
}
