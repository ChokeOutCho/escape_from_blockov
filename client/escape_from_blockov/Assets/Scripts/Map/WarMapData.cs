// 남극 맵 지명 표 - map/antarctic/export_regions.py가 생성 (직접 고치지 말 것)
//  원본: map/antarctic/antarctic_v1.json (regions, war)
//  서버 server/GameServer/WarMapData.h와 같은 값. 영토 단위 = 거점, 위치의 거점 = 가장 가까운 거점
using UnityEngine;

public static class WarMapData
{
    public const int WorldW = 1320, WorldH = 1320;
    public const int Count = 15;
    public const int BaseL = 10, BaseR = 4;

    public static readonly string[] Ids = { "research", "barracks", "icebreaker", "comms", "fuel", "power", "port", "runway", "village", "oldbase", "maze", "observatory", "drill", "whale", "berg" };
    public static readonly string[] Labels = { "중앙 연구기지", "대형 막사", "좌초한 쇄빙선", "통신 기지", "연료 저장소", "발전소", "보급항", "빙상 활주로", "펭귄 마을", "버려진 기지", "얼음 미로", "천문대", "시추 기지", "고래 무덤", "빙산 해변" };
    public static readonly Vector2[] Pos =
    {
        new Vector2(640.0f, 680.0f),
        new Vector2(300.0f, 935.0f),
        new Vector2(1080.0f, 330.0f),
        new Vector2(1040.0f, 980.0f),
        new Vector2(1165.0f, 660.0f),
        new Vector2(950.0f, 500.0f),
        new Vector2(900.0f, 170.0f),
        new Vector2(540.0f, 270.0f),
        new Vector2(235.0f, 290.0f),
        new Vector2(420.0f, 455.0f),
        new Vector2(185.0f, 640.0f),
        new Vector2(620.0f, 1130.0f),
        new Vector2(905.0f, 850.0f),
        new Vector2(225.0f, 1130.0f),
        new Vector2(1120.0f, 1165.0f),
    };
    public static readonly byte[] StartOwner = { 2, 0, 1, 1, 1, 1, 2, 2, 0, 0, 0, 2, 2, 0, 1 };
    public static readonly bool[] IsBase = { false, false, false, false, true, false, false, false, false, false, true, false, false, false, false };
    public static readonly int[][] Adj =
    {
        new[] { 1, 9, 12, 5 },     // research
        new[] { 10, 13, 11, 0 },     // barracks
        new[] { 6, 4, 5 },     // icebreaker
        new[] { 4, 12, 14 },     // comms
        new[] { 2, 5, 3 },     // fuel
        new[] { 0, 2, 4 },     // power
        new[] { 7, 2 },     // port
        new[] { 8, 9, 6 },     // runway
        new[] { 10, 7 },     // village
        new[] { 10, 7, 0 },     // oldbase
        new[] { 1, 8, 9 },     // maze
        new[] { 1, 14, 12, 13 },     // observatory
        new[] { 0, 3, 11 },     // drill
        new[] { 1, 11 },     // whale
        new[] { 3, 11 },     // berg
    };

    /// <summary>부활 거점 (번호 = 서버 부활 거점 id): 거점 번호, 위치</summary>
    public static readonly int[] SpawnPoint = { 0, 1, 2, 3, 4, 4, 4, 5, 6, 7, 8, 9, 10, 10, 10, 11, 12, 13, 14 };
    public static readonly Vector2[] SpawnPos =
    {
        new Vector2(640.0f, 680.0f),     // research
        new Vector2(300.0f, 935.0f),     // barracks
        new Vector2(1080.0f, 330.0f),     // icebreaker
        new Vector2(1040.0f, 980.0f),     // comms
        new Vector2(1112.0f, 665.0f),     // fuel
        new Vector2(1112.0f, 678.0f),     // fuel
        new Vector2(1112.0f, 690.0f),     // fuel
        new Vector2(950.0f, 500.0f),     // power
        new Vector2(900.0f, 170.0f),     // port
        new Vector2(540.0f, 270.0f),     // runway
        new Vector2(235.0f, 290.0f),     // village
        new Vector2(420.0f, 455.0f),     // oldbase
        new Vector2(262.0f, 640.0f),     // maze
        new Vector2(262.0f, 653.0f),     // maze
        new Vector2(262.0f, 668.0f),     // maze
        new Vector2(620.0f, 1130.0f),     // observatory
        new Vector2(905.0f, 850.0f),     // drill
        new Vector2(225.0f, 1130.0f),     // whale
        new Vector2(1120.0f, 1165.0f),     // berg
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
