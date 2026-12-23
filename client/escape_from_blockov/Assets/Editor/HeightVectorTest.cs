using System.IO;
using Blockov.Game;
using UnityEditor;
using UnityEngine;

namespace Blockov.EditorTools
{
    /// <summary>
    /// v13 높이 필드 공통 테스트 (game-spec 24장): 서버가 만든 server/GameServer/test/height_vectors.json의 입력을
    /// 클라 ObstacleMap.StepMove로 돌려 서버 결과(막힘·y·vy·공중·위치)와 같은지 본다.
    /// 메뉴 Blockov/Test/Height Vectors (batchmode: -executeMethod Blockov.EditorTools.HeightVectorTest.RunBatch)
    /// 벡터 다시 만들기: server/GameServer에서 g++ -std=c++20 -I. test/height_vectors_gen.cpp ObstacleMap.cpp -o hvgen
    ///                  ./hvgen ../../map/v11/out/obstacles.bmp ../../map/v11/out/floor.raw > test/height_vectors.json
    /// </summary>
    public static class HeightVectorTest
    {
        [System.Serializable] class Params { public float jumpVelocity, gravity, stepHeight, radius; }
        [System.Serializable] class In { public float y, vy, ax, az, bx, bz, dt, tol; public int air; }
        [System.Serializable] class Out { public int ok, air; public float y, vy, x, z; }
        [System.Serializable] class Case { public string name; public In @in; public Out @out; }
        [System.Serializable] class File_ { public Params @params; public uint floorHash; public Case[] cases; }

        static string VectorPath => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "..", "server", "GameServer", "test", "height_vectors.json"));

        [MenuItem("Blockov/Test/Height Vectors", priority = 300)]
        public static void RunMenu() => Debug.Log(Run(out _));

        public static void RunBatch()
        {
            Debug.Log(MapV11Builder.ApplyToArena());     // 벡터는 게임 맵 위치를 쓴다 → 지금 맵을 먼저 적용
            string msg = Run(out int fails);
            Debug.Log(msg);
            EditorApplication.Exit(fails == 0 ? 0 : 1);
        }

        public static string Run(out int fails)
        {
            fails = 0;
            if (!File.Exists(VectorPath)) { fails = 1; return "[HeightVectorTest] 없음: " + VectorPath; }
            var f = JsonUtility.FromJson<File_>(File.ReadAllText(VectorPath));
            ObstacleMap.EnsureLoaded();
            var sb = new System.Text.StringBuilder();
            if (Mathf.Abs(f.@params.jumpVelocity - GameSession.JumpVelocity) > 1e-4f || Mathf.Abs(f.@params.gravity - GameSession.Gravity) > 1e-4f ||
                Mathf.Abs(f.@params.stepHeight - GameSession.StepHeight) > 1e-4f)
            { fails++; sb.AppendLine($"  FAIL 상수 다름: 서버 {f.@params.jumpVelocity}/{f.@params.gravity}/{f.@params.stepHeight}, 클라 {GameSession.JumpVelocity}/{GameSession.Gravity}/{GameSession.StepHeight}"); }
            if (f.floorHash != ObstacleMap.FloorHash) { fails++; sb.AppendLine($"  FAIL floor 해시 서버 0x{f.floorHash:X8} / 클라 0x{ObstacleMap.FloorHash:X8}"); }
            foreach (var c in f.cases)
            {
                var s = new ObstacleMap.VState { Y = c.@in.y, Vy = c.@in.vy, Air = c.@in.air != 0 };
                bool ok = ObstacleMap.StepMove(ref s, new Vector2(c.@in.ax, c.@in.az), new Vector2(c.@in.bx, c.@in.bz), c.@in.dt, f.@params.radius, c.@in.tol, out var p);
                bool same = (ok ? 1 : 0) == c.@out.ok && (s.Air ? 1 : 0) == c.@out.air && Mathf.Abs(s.Y - c.@out.y) < 0.01f && Mathf.Abs(s.Vy - c.@out.vy) < 0.01f &&
                            Mathf.Abs(p.x - c.@out.x) < 0.01f && Mathf.Abs(p.y - c.@out.z) < 0.01f;
                if (!same) fails++;
                sb.AppendLine($"  {(same ? "ok  " : "FAIL")} {c.name}: ok {ok} y {s.Y:0.000} vy {s.Vy:0.000} air {s.Air} pos ({p.x:0.00},{p.y:0.00})" +
                              (same ? "" : $"  ← 서버 ok {c.@out.ok} y {c.@out.y:0.000} vy {c.@out.vy:0.000} air {c.@out.air} pos ({c.@out.x:0.00},{c.@out.z:0.00})"));
            }
            return $"[HeightVectorTest] {(fails == 0 ? "ALL PASS" : fails + " FAIL")} ({f.cases.Length} cases)\n" + sb;
        }
    }
}
